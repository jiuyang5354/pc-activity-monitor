// KoraLiquidGlassNative.cpp
// 160Hz+ hardware compositor-clock VSync-locked DirectComposition + D3D11 +
// DXGI Output5 liquid-glass & smin fusion engine for Kora Mini HUD + Desktop Dock.
//
// Key Performance Architecture:
//  1. Zero-VRAM full-desktop DirectComposition stage (Klg_CreatePanelForStage):
//     0 SetWindowPos during drag, inertial glide, or hover expand/collapse.
//  2. Dynamic Split / Merged 3-Visual DComp Architecture (rootVisual -> hud/dock/fusion):
//     - Separated (~95% of time): HUD & Dock render independently in compact swapchains,
//       each skipping draws completely (0 GPU work) when idle & untouched by DXGI dirty rects.
//     - Fused (HUD inside Dock smin proximity): atomic single-Commit swap to compact union
//       fusionVisual rendering ONE single smin(dHud, dDock, mergeK) pass with BOTH overlays.
//  3. Hardware VSync lock via DCompositionWaitForCompositorClock(1, &g_ctrlEvent):
//     runs at the monitor's exact refresh rate (e.g. 160.0 Hz / 6.25 ms on 4K 160Hz HDR).
//  4. Native C++ AboveNormal-thread physics:
//     - 2nd-order HUD springs + direct GetCursorPos() drag sampling
//     - Closed-form damped harmonic Dock water-drop spring (z=0.53, wn=11.1) +
//       velocity stretch + trailing smin satellite droplet split/merge (1:1 index.html).
//  5. Triple-buffered DXGI_SWAP_EFFECT_FLIP_DISCARD (BufferCount=3): zero Present stalls.
//  6. Single-swapchain GPU overlay compositing (OverlayTex t1 + DockOverlayTex t2).
//  7. Zero-stall 2-slot async PS_Luma HDR-normalized probes for both HUD and Dock.

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif

#include <windows.h>
#include <dwmapi.h>
#include <d2d1.h>
#include <d3d11_1.h>
#include <dxgi1_5.h>
#include <dcomp.h>
#include <d3dcompiler.h>
#include <wrl/client.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#define KORALIQUIDGLASSNATIVE_EXPORTS
#include "KoraLiquidGlassNative.h"

using Microsoft::WRL::ComPtr;

namespace {

typedef DWORD(WINAPI* PFN_DCompWaitForCompositorClock)(UINT, const HANDLE*, DWORD);

constexpr float kRippleDuration = 1.80f;
constexpr int   kLumaW = 8;
constexpr int   kLumaH = 4;
constexpr UINT  WM_KLG_IS_SUPPORTED = WM_APP + 1;
constexpr UINT  WM_KLG_CREATE_PANEL = WM_APP + 2;
constexpr UINT  WM_KLG_DESTROY_PANEL = WM_APP + 3;
constexpr UINT  WM_KLG_REASSERT = WM_APP + 4;

constexpr wchar_t kWorkerClassName[] = L"KoraLiquidGlassWorkerV7";
constexpr wchar_t kBackdropClassName[] = L"KoraLiquidGlassBackdropV7";

// Error codes returned via Klg_GetLastError()
constexpr int kErrOk = 0;
constexpr int kErrOsTooOld = 1001;
constexpr int kErrNoAdapter = 1002;
constexpr int kErrD3DCreate = 1003;
constexpr int kErrDCompCreate = 1004;
constexpr int kErrShaderVS = 1005;
constexpr int kErrShaderPS = 1006;
constexpr int kErrWindowCreate = 1007;
constexpr int kErrCaptureExclude = 1008;
constexpr int kErrGpuResources = 1009;
constexpr int kErrDCompTarget = 1010;
constexpr int kErrDuplication = 1011;

struct Ripple
{
    float screenX = 0.0f;
    float screenY = 0.0f;
    float age = 0.0f;
    float amp = 0.0f;
    bool active = false;
};

struct CbLayout
{
    float uRes[4];              // active viewport w, h, dpiScale, mergeK px
    float uPillRect[4];         // HUD pill center (viewport-local px), halfW, halfH
    float uCropBounds[4];       // validMinU, validMinV, validMaxU, validMaxV
    float uCropScale[4];        // curW/capW, curH/capH, 1/capW, 1/capH
    float uOverlayScale[4];     // 1/hudOvCapW, 1/hudOvCapH, active hudOvW, active hudOvH
    float uColorParams[4];      // hdrMode, sdrWhiteScale, hasHud (0|1), hasDock (0|1)
    float uHudMeta[4];          // squashX, squashY, hudCornerRadiusPx, hasDesktopTex (0|1)
    float uOpt1[4];             // refractStrengthDip, bevelWidthDip, chromatic, frost
    float uOpt2[4];             // specular, bodyTint, lightness, unused
    float uPointer[4];          // pointer viewport-local x, y, intensity, unused
    float uRip[4][4];           // [i] = viewport-local x, y, ageSec, amp
    float uDockRect[4];         // Dock capsule center (viewport-local px), halfW, halfH
    float uDropA[4];            // Active water-drop center (viewport-local px), halfLen px, rad px
    float uDropB[4];            // Trailing satellite droplet center (viewport-local px), halfLen px, rad px
    float uDockOverlayScale[4]; // 1/dockOvCapW, 1/dockOvCapH, active dockOvW, active dockOvH
    float uOverlayOrigins[4];   // xy = HUD overlay origin (vp-local px), zw = Dock overlay origin (vp-local px)
    float uEdgeWall[4];         // xy = screen wall rect center (vp-local px), zw = halfW, halfH px
    float uEdgeParams[4];       // x = edgeSmoothK px, y = pullBoost, z = activeEdge (0..4), w = edgeBlend (0..1)
};
static_assert(sizeof(CbLayout) == 21 * 16, "CbLayout must match Shaders.hlsl GlassParams");

struct SwapSurface
{
    ComPtr<IDXGISwapChain1> swapChain;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<IDCompositionVisual3> visual;
    ComPtr<ID3D11Texture2D> cropTex;
    ComPtr<ID3D11ShaderResourceView> cropSrv;
    DXGI_FORMAT cropFormat = DXGI_FORMAT_UNKNOWN;
    int capW = 0, capH = 0;
    float validMinU = 0.001f, validMinV = 0.001f, validMaxU = 0.999f, validMaxV = 0.999f;
    bool hasCropContent = false;
    float lastOffsetX = -999999.0f, lastOffsetY = -999999.0f;
    int lastClipW = -1, lastClipH = -1;
    float lastOpacity = -1.0f;
    bool expectSelfEcho = false;
    RECT lastPresentRect = {};
    double lastPresentMs = -1000.0;

    void Reset()
    {
        visual.Reset();
        rtv.Reset();
        swapChain.Reset();
        cropSrv.Reset();
        cropTex.Reset();
        cropFormat = DXGI_FORMAT_UNKNOWN;
        capW = capH = 0;
        hasCropContent = false;
        lastOffsetX = lastOffsetY = -999999.0f;
        lastClipW = lastClipH = -1;
        lastOpacity = -1.0f;
        expectSelfEcho = false;
        lastPresentRect = {};
        lastPresentMs = -1000.0;
    }
};

struct OverlaySlot
{
    ComPtr<ID3D11Texture2D> tex;
    ComPtr<ID3D11ShaderResourceView> srv;
    int capW = 0, capH = 0;
    int activeW = 0, activeH = 0;
    std::vector<uint8_t> uploadScratch;

    void ResetGpuOnly()
    {
        srv.Reset();
        tex.Reset();
        capW = capH = 0;
    }
};

struct LumaProbeRing
{
    ComPtr<ID3D11Texture2D> tex;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11Texture2D> staging[2];
    int writeIdx = 0;
    bool pending[2] = { false, false };
    double lastProbeMs = -1000.0;

    void Reset()
    {
        rtv.Reset();
        staging[0].Reset();
        staging[1].Reset();
        tex.Reset();
        writeIdx = 0;
        pending[0] = pending[1] = false;
        lastProbeMs = -1000.0;
    }
};

// Lightweight input/output state protected briefly (<1 us) by g_mutex or atomics.
struct PanelSharedState
{
    int stageOriginX = 0, stageOriginY = 0;
    int x = 0, y = 0, width = 1, height = 1;
    int marginL = 0, marginT = 0, marginR = 0, marginB = 0;
    float dpiScale = 1.0f;
    float cornerRadiusPx = 16.0f;
    float squashX = 1.0f, squashY = 1.0f;

    // Native 160Hz C++ HUD spring physics commands (UI thread -> render thread)
    bool hasSpringCmd = false;
    bool springSnap = false;
    float cmdTargetCx = 0.0f, cmdTargetCy = 0.0f;
    float cmdTargetW = 160.0f, cmdTargetH = 40.0f;

    bool hasDragCmd = false;
    bool cmdDragging = false;
    float cmdGrabOffX = 0.0f, cmdGrabOffY = 0.0f;
    float cmdMinCx = 0.0f, cmdMinCy = 0.0f, cmdMaxCx = 3840.0f, cmdMaxCy = 2160.0f;

    bool hasClampCmd = false;
    float cmdClampMinCx = 0.0f, cmdClampMinCy = 0.0f, cmdClampMaxCx = 3840.0f, cmdClampMaxCy = 2160.0f;

    float pendingSqImpX = 0.0f, pendingSqImpY = 0.0f;

    // Optical parameters (shared across HUD, Dock, and smin bridge)
    float refractStrengthDip = 24.0f;
    float bevelWidthDip = 10.0f;
    float chromatic = 0.18f;
    float frost = 0.35f;
    float specular = 0.95f;
    float bodyTint = 0.17f;
    float lightness = 0.08f;
    float mergeRadiusDip = 16.0f;

    // 05-liquid-dock 4-edge screen-border liquid glass fusion config (enabled by default!)
    bool edgeDockEnabled = true;
    float edgeSmoothKDip = 24.0f;
    float edgeDetachDip = 36.0f;
    float edgeSnapDip = 24.0f;
    bool edgeAutoHide = false;
    bool edgeRevealed = true;
    bool hasEdgeSnapCmd = false;
    int cmdSnapEdge = 0; // 0=undock, 1=Top, 2=Bottom, 3=Left, 4=Right

    // Separate HUD & Dock hover pointers (pill-local coords)
    float hudPtrX = 0.0f, hudPtrY = 0.0f, hudPtrIntensity = 0.0f;
    float dockPtrX = 0.0f, dockPtrY = 0.0f, dockPtrIntensity = 0.0f;

    // Pending ripples (pill-local coords)
    float pendingHudRipX = 0.0f, pendingHudRipY = 0.0f;
    bool hasPendingHudRip = false;
    float pendingDockRipX = 0.0f, pendingDockRipY = 0.0f;
    bool hasPendingDockRip = false;

    // Companion secondary Liquid Glass panel configuration (e.g. Liquid Glass Tweaks panel)
    bool hasDockConfigCmd = false;
    bool dockEnabled = false;
    int dockX = 0, dockY = 0, dockW = 0, dockH = 0;
    int dockMarginL = 0, dockMarginT = 0, dockMarginR = 0, dockMarginB = 0;
    float dockCornerRadiusPx = 0.0f;

    bool hasDockSelectCmd = false;
    float cmdDockLocalCx = 0.0f;
    float cmdDockLocalCy = 0.0f;
    float cmdDockTabW = 64.0f;
    float cmdDockTabH = 0.0f;
    bool cmdDockSnap = true;

    // Pending premultiplied BGRA overlay uploads
    std::vector<uint8_t> pendingOverlayBgra;
    int pendingOverlayW = 0;
    int pendingOverlayH = 0;
    bool overlayDirty = false;

    std::vector<uint8_t> pendingDockOverlayBgra;
    int pendingDockOverlayW = 0;
    int pendingDockOverlayH = 0;
    bool dockOverlayDirty = false;

    float targetOpacity = 0.0f;
    float maxOpacity = 1.0f;
    float opacityStepPerMs = 1.0f;

    bool dirty = true;
    bool dockDirty = true;
    bool boundsDirty = true;

    // Lock-free atomic outputs (render thread -> UI thread)
    std::atomic<float> measuredLuma{-1.0f};
    std::atomic<float> measuredDockLuma{-1.0f};
    std::atomic<float> outPillCx{0.0f};
    std::atomic<float> outPillCy{0.0f};
    std::atomic<float> outPillW{160.0f};
    std::atomic<float> outPillH{40.0f};
    std::atomic<float> outSquashX{1.0f};
    std::atomic<float> outSquashY{1.0f};
    std::atomic<int>   outMoving{0};
    std::atomic<int>   outDockedEdge{0};

    std::atomic<int> diagAdapter{-1};
    std::atomic<int> diagOutput{-1};
    std::atomic<int> diagPresented{0};
};

// Render-thread-only GPU & physics panel object (NEVER touched from UI thread!).
struct RenderPanelObj
{
    int id = 0;
    HWND hwnd = nullptr;
    HWND ownerHwnd = nullptr;
    HWND contentHwnd = nullptr;
    bool externalHwnd = false;
    bool stageMode = false;

    std::shared_ptr<PanelSharedState> shared;

    int stageOriginX = 0, stageOriginY = 0;
    int curX = 0, curY = 0, curW = 0, curH = 0;
    float currentOpacity = 0.0f;
    float lastCommittedOpacity = -1.0f;

    // Native C++ 2nd-order HUD spring state (1:1 parity with index.html)
    bool useNativePhysics = false;
    bool dragging = false;
    float grabOffX = 0.0f, grabOffY = 0.0f;
    float minCx = 0.0f, minCy = 0.0f, maxCx = 3840.0f, maxCy = 2160.0f;

    float curCx = 0.0f, curCy = 0.0f, targetCx = 0.0f, targetCy = 0.0f;
    float velX = 0.0f, velY = 0.0f;
    float curPillW = 160.0f, curPillH = 40.0f, targetPillW = 160.0f, targetPillH = 40.0f;
    float velW = 0.0f, velH = 0.0f;
    float sqX = 1.0f, sqY = 1.0f, vSqX = 0.0f, vSqY = 0.0f;

    // Companion secondary glass panel state & closed-form damped-spring + trailing satellite droplet
    bool dockEnabled = false;
    int dockX = 0, dockY = 0, dockW = 0, dockH = 0;
    int dockMarginL = 0, dockMarginT = 0, dockMarginR = 0, dockMarginB = 0;
    float dockCornerRadiusPx = 0.0f;
    bool dockHasDrop = false;
    float dockDropX = 0.0f, dockDropY = 0.0f, dockDropW = 64.0f, dockDropH = 34.0f;
    float dockFromX = 0.0f, dockFromW = 64.0f;
    float dockTargetX = 0.0f, dockTargetW = 64.0f;
    float dockAnimT = 10.0f;
    float dockSatX = 0.0f, dockSatRad = 0.0f, dockSatAge = 10.0f;

    // Smooth pointer sheen in screen coordinates
    float ptrScreenX = 0.0f, ptrScreenY = 0.0f;
    float ptrAlpha = 0.0f;

    // Dynamic split/merged mode tracking
    bool isMerged = false;

    // 05-liquid-dock 4-edge screen-border liquid glass fusion runtime state
    int dockedEdge = 0;      // 0=None, 1=Top, 2=Bottom, 3=Left, 4=Right
    int visualEdge = 0;      // Last active edge while edgeBlend springs back to 0
    float edgeBlend = 0.0f;
    float edgeBlendVel = 0.0f;
    float edgePullRatio = 0.0f;
    float dockPullOriginX = 0.0f;
    float dockPullOriginY = 0.0f;
    float collapsedHorizW = 0.0f;
    float collapsedHorizH = 0.0f;
    RECT edgeMonRect = { 0, 0, 1920, 1080 };
    RECT edgeWorkRect = { 0, 0, 1920, 1040 };

    // Unified screen-space water ripples (propagate across smin fusion bridge!)
    Ripple ripples[4];

    // DirectComposition root + 3 dynamic swapchain surfaces
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual3> rootVisual;
    SwapSurface hudSurf;
    SwapSurface dockSurf;
    SwapSurface fusionSurf;

    ComPtr<ID3D11Buffer> cbuffer;
    ComPtr<ID3D11Buffer> dockCbuffer;

    OverlaySlot hudOverlay;
    OverlaySlot dockOverlay;

    LumaProbeRing hudLuma;
    LumaProbeRing dockLuma;

    int adapterIndex = -1;
    int outputIndex = -1;
    int framesPresented = 0;
};

struct CreatePanelReq
{
    HWND stageHwnd;
    HWND ownerHwnd;
    HWND contentHwnd;
    bool stageMode;
    int stageOriginX, stageOriginY;
    int x, y, width, height;
    float dpiScale;
    float cornerRadiusPx;
    int outPanelId;
};

// ------------------------------------------------------------- global state
std::mutex g_mutex;
std::map<int, std::shared_ptr<PanelSharedState>> g_sharedPanels;
std::map<int, std::unique_ptr<RenderPanelObj>> g_renderPanels;

std::atomic<int> g_nextId{1};
std::atomic<int> g_supportedCache{-1};
std::atomic<int> g_lastError{kErrOk};
std::atomic<int> g_framesCaptured{0};

std::mutex g_workerLifeMutex;
bool g_workerStarted = false;
std::atomic<bool> g_shutdownRequested{false};
HANDLE g_workerReadyEvent = nullptr;
HANDLE g_wakeEvent = nullptr;
HANDLE g_ctrlEvent = nullptr;
DWORD g_workerThreadId = 0;
HWND g_messageWnd = nullptr;
std::thread g_worker;

PFN_DCompWaitForCompositorClock g_pDCompWaitClock = nullptr;

// Render-thread-only GPU objects
ComPtr<IDXGIFactory2> g_dxgiFactory;
ComPtr<ID3D11Device> g_device;
ComPtr<ID3D11DeviceContext> g_context;
ComPtr<IDCompositionDesktopDevice> g_dcompDevice;
ComPtr<ID3D11VertexShader> g_vs;
ComPtr<ID3D11PixelShader> g_ps;
ComPtr<ID3D11PixelShader> g_psLuma;
ComPtr<ID3D11SamplerState> g_sampler;

int g_deviceAdapterIndex = -1;
ComPtr<IDXGIOutputDuplication> g_duplication;
int g_duplicationOutputIndex = -1;
DXGI_OUTPUT_DESC g_duplicationDesc = {};
bool g_outputIsHdr = false;
float g_sdrWhiteScale = 1.0f;

ComPtr<ID3D11Texture2D> g_desktopTex;
UINT g_desktopW = 0, g_desktopH = 0;
DXGI_FORMAT g_desktopFormat = DXGI_FORMAT_UNKNOWN;
bool g_hasDesktopFrame = false;
bool g_fullDesktopDirty = true;
std::vector<uint8_t> g_metaBuf;
std::vector<RECT> g_lastDirtyRects;
double g_lastDuplRetryMs = -1000.0;
double g_lastColorCheckMs = -10000.0;

// --------------------------------------------------------------- utilities
inline float ClampF(float v, float lo, float hi)
{
    return v < lo ? lo : (v > hi ? hi : v);
}

// Closed-form damped harmonic spring (1:1 parity with index.html: z=0.53, wn=11.1)
float EvalDampedSpring(float t)
{
    if (t <= 0.0f) return 0.0f;
    if (t >= 1.25f) return 1.0f;
    constexpr float z = 0.53f;
    constexpr float wn = 11.1f;
    const float sq = std::sqrt(1.0f - z * z);
    const float wd = wn * sq;
    const float k = z / sq;
    return 1.0f - std::exp(-z * wn * t) * (std::cos(wd * t) + k * std::sin(wd * t));
}

double NowMs()
{
    static LARGE_INTEGER freq = {};
    if (freq.QuadPart == 0) QueryPerformanceFrequency(&freq);
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return (double)t.QuadPart * 1000.0 / (double)freq.QuadPart;
}

int AlignUp(int v, int tile)
{
    int clamped = std::max(1, v);
    return ((clamped + tile - 1) / tile) * tile;
}

void ComputeSwapCapacity(int reqW, int reqH, float dpiScale, int& outCapW, int& outCapH)
{
    float s = std::max(1.0f, dpiScale);
    int minExpandedW = (int)std::ceil(420.0f * s);
    int minExpandedH = (int)std::ceil(164.0f * s);
    outCapW = AlignUp(std::max(reqW, minExpandedW), 64);
    outCapH = AlignUp(std::max(reqH, minExpandedH), 32);
}

bool IsWin10_2004OrGreater()
{
    typedef LONG(WINAPI* RtlGetVersionFn)(PRTL_OSVERSIONINFOW);
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll) return false;
    auto fn = reinterpret_cast<RtlGetVersionFn>(GetProcAddress(ntdll, "RtlGetVersion"));
    if (!fn) return false;
    RTL_OSVERSIONINFOW info = {};
    info.dwOSVersionInfoSize = sizeof(info);
    if (fn(&info) != 0) return false;
    return (info.dwMajorVersion > 10) ||
           (info.dwMajorVersion == 10 && info.dwBuildNumber >= 19041);
}

void QueryOutputColorInfo(const wchar_t* gdiDeviceName, bool& outIsHdr, float& outSdrWhiteScale)
{
    outIsHdr = false;
    outSdrWhiteScale = 1.0f;

    UINT32 pathCount = 0, modeCount = 0;
    if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &pathCount, &modeCount) != ERROR_SUCCESS || pathCount == 0)
        return;

    std::vector<DISPLAYCONFIG_PATH_INFO> paths(pathCount);
    std::vector<DISPLAYCONFIG_MODE_INFO> modes(modeCount);
    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &pathCount, paths.data(), &modeCount, modes.data(), nullptr) != ERROR_SUCCESS)
        return;

    for (UINT32 i = 0; i < pathCount; ++i)
    {
        DISPLAYCONFIG_SOURCE_DEVICE_NAME srcName = {};
        srcName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
        srcName.header.size = sizeof(srcName);
        srcName.header.adapterId = paths[i].sourceInfo.adapterId;
        srcName.header.id = paths[i].sourceInfo.id;
        if (DisplayConfigGetDeviceInfo(&srcName.header) != ERROR_SUCCESS)
            continue;

        if (gdiDeviceName && gdiDeviceName[0] != L'\0' &&
            _wcsicmp(srcName.viewGdiDeviceName, gdiDeviceName) != 0)
            continue;

        DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO ac = {};
        ac.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
        ac.header.size = sizeof(ac);
        ac.header.adapterId = paths[i].targetInfo.adapterId;
        ac.header.id = paths[i].targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&ac.header) == ERROR_SUCCESS)
        {
            outIsHdr = (ac.value & 0x2u) != 0;
        }

        DISPLAYCONFIG_SDR_WHITE_LEVEL sdr = {};
        sdr.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
        sdr.header.size = sizeof(sdr);
        sdr.header.adapterId = paths[i].targetInfo.adapterId;
        sdr.header.id = paths[i].targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&sdr.header) == ERROR_SUCCESS && sdr.SDRWhiteLevel >= 1000)
        {
            outSdrWhiteScale = std::max(1.0f, (float)sdr.SDRWhiteLevel / 1000.0f);
        }
        return;
    }
}

bool FindOutputForPoint(int x, int y, int& outAdapter, int& outOutput)
{
    if (!g_dxgiFactory)
    {
        if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory2), &g_dxgiFactory)))
            return false;
    }

    int fallbackAdapter = -1, fallbackOutput = -1;
    for (UINT a = 0;; ++a)
    {
        ComPtr<IDXGIAdapter1> adapter;
        if (g_dxgiFactory->EnumAdapters1(a, &adapter) != S_OK) break;

        DXGI_ADAPTER_DESC1 adesc = {};
        adapter->GetDesc1(&adesc);
        if (adesc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;

        for (UINT o = 0;; ++o)
        {
            ComPtr<IDXGIOutput> output;
            if (adapter->EnumOutputs(o, &output) != S_OK) break;

            DXGI_OUTPUT_DESC odesc = {};
            output->GetDesc(&odesc);
            if (!odesc.AttachedToDesktop) continue;

            if (fallbackAdapter < 0)
            {
                fallbackAdapter = (int)a;
                fallbackOutput = (int)o;
            }
            if (x >= odesc.DesktopCoordinates.left && x < odesc.DesktopCoordinates.right &&
                y >= odesc.DesktopCoordinates.top && y < odesc.DesktopCoordinates.bottom)
            {
                outAdapter = (int)a;
                outOutput = (int)o;
                return true;
            }
        }
    }

    if (fallbackAdapter >= 0)
    {
        outAdapter = fallbackAdapter;
        outOutput = fallbackOutput;
        return true;
    }
    return false;
}

bool EnsureDeviceCreated(int preferredAdapter)
{
    if (g_device) return true;

    if (!IsWin10_2004OrGreater())
    {
        g_lastError.store(kErrOsTooOld);
        return false;
    }

    if (!g_dxgiFactory)
    {
        if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory2), &g_dxgiFactory)))
        {
            g_lastError.store(kErrNoAdapter);
            return false;
        }
    }

    int adapterIdx = preferredAdapter;
    int dummyOut = 0;
    if (adapterIdx < 0) FindOutputForPoint(0, 0, adapterIdx, dummyOut);

    ComPtr<IDXGIAdapter1> chosenAdapter;
    if (adapterIdx >= 0)
    {
        if (g_dxgiFactory->EnumAdapters1((UINT)adapterIdx, &chosenAdapter) != S_OK)
            chosenAdapter.Reset();
    }

    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
    D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
    D3D_FEATURE_LEVEL got = D3D_FEATURE_LEVEL_11_0;
    HRESULT hr = D3D11CreateDevice(
        chosenAdapter ? chosenAdapter.Get() : nullptr,
        chosenAdapter ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE,
        nullptr, flags,
        levels, ARRAYSIZE(levels), D3D11_SDK_VERSION,
        &g_device, &got, &g_context);
    if (FAILED(hr))
    {
        g_lastError.store(kErrD3DCreate);
        return false;
    }
    g_deviceAdapterIndex = adapterIdx >= 0 ? adapterIdx : 0;

    ComPtr<IDXGIDevice1> dxgiDevice1;
    if (SUCCEEDED(g_device.As(&dxgiDevice1)) && dxgiDevice1)
    {
        dxgiDevice1->SetMaximumFrameLatency(2);
    }

    ComPtr<IDXGIDevice> dxgiDevice;
    if (FAILED(g_device.As(&dxgiDevice)))
    {
        g_device.Reset(); g_context.Reset();
        g_lastError.store(kErrD3DCreate);
        return false;
    }

    ComPtr<IDXGIAdapter> devAdapter;
    dxgiDevice->GetAdapter(&devAdapter);
    if (devAdapter)
    {
        ComPtr<IDXGIFactory2> devFactory;
        if (SUCCEEDED(devAdapter->GetParent(__uuidof(IDXGIFactory2), &devFactory)))
            g_dxgiFactory = devFactory;
    }

    hr = DCompositionCreateDevice2(dxgiDevice.Get(), __uuidof(IDCompositionDesktopDevice), &g_dcompDevice);
    if (FAILED(hr))
    {
        g_device.Reset(); g_context.Reset();
        g_lastError.store(kErrDCompCreate);
        return false;
    }

    HMODULE hDcomp = GetModuleHandleW(L"dcomp.dll");
    if (!hDcomp) hDcomp = LoadLibraryW(L"dcomp.dll");
    if (hDcomp)
    {
        g_pDCompWaitClock = reinterpret_cast<PFN_DCompWaitForCompositorClock>(
            GetProcAddress(hDcomp, "DCompositionWaitForCompositorClock"));
    }

    wchar_t modulePath[MAX_PATH] = {};
    HMODULE self = nullptr;
    GetModuleHandleExW(
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&EnsureDeviceCreated), &self);
    GetModuleFileNameW(self, modulePath, MAX_PATH);
    std::wstring dir(modulePath);
    size_t slash = dir.find_last_of(L"\\/");
    if (slash != std::wstring::npos) dir = dir.substr(0, slash);
    std::wstring shaderPath = dir + L"\\Shaders.hlsl";

    ComPtr<ID3DBlob> vsBlob, psBlob, lumaBlob, errBlob;
    hr = D3DCompileFromFile(shaderPath.c_str(), nullptr, nullptr, "VS", "vs_5_0", 0, 0, &vsBlob, &errBlob);
    if (FAILED(hr))
    {
        g_dcompDevice.Reset(); g_device.Reset(); g_context.Reset();
        g_lastError.store(kErrShaderVS);
        return false;
    }
    hr = D3DCompileFromFile(shaderPath.c_str(), nullptr, nullptr, "PS", "ps_5_0", 0, 0, &psBlob, &errBlob);
    if (FAILED(hr))
    {
        g_dcompDevice.Reset(); g_device.Reset(); g_context.Reset();
        g_lastError.store(kErrShaderPS);
        return false;
    }
    D3DCompileFromFile(shaderPath.c_str(), nullptr, nullptr, "PS_Luma", "ps_5_0", 0, 0, &lumaBlob, &errBlob);

    if (FAILED(g_device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &g_vs)) ||
        FAILED(g_device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &g_ps)))
    {
        g_dcompDevice.Reset(); g_device.Reset(); g_context.Reset();
        g_lastError.store(kErrShaderPS);
        return false;
    }
    if (lumaBlob)
    {
        g_device->CreatePixelShader(lumaBlob->GetBufferPointer(), lumaBlob->GetBufferSize(), nullptr, &g_psLuma);
    }

    D3D11_SAMPLER_DESC sampDesc = {};
    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sampDesc.AddressU = sampDesc.AddressV = sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    g_device->CreateSamplerState(&sampDesc, &g_sampler);

    g_lastError.store(kErrOk);
    return true;
}

bool EnsureDuplication(int outputIndex, bool* outDeviceLost = nullptr)
{
    if (!g_device) return false;
    if (g_duplication && g_duplicationOutputIndex == outputIndex) return true;

    double nowMs = NowMs();
    if (!g_duplication && (nowMs - g_lastDuplRetryMs) < 350.0)
        return false;
    g_lastDuplRetryMs = nowMs;

    g_duplication.Reset();
    g_hasDesktopFrame = false;

    if (g_device->GetDeviceRemovedReason() != S_OK)
    {
        if (outDeviceLost) *outDeviceLost = true;
        return false;
    }

    ComPtr<IDXGIDevice> dxgiDevice;
    if (FAILED(g_device.As(&dxgiDevice))) return false;
    ComPtr<IDXGIAdapter> adapter;
    if (FAILED(dxgiDevice->GetAdapter(&adapter))) return false;

    ComPtr<IDXGIOutput> output;
    if (adapter->EnumOutputs((UINT)std::max(0, outputIndex), &output) != S_OK)
    {
        if (adapter->EnumOutputs(0, &output) != S_OK)
        {
            g_lastError.store(kErrDuplication);
            return false;
        }
        outputIndex = 0;
    }

    output->GetDesc(&g_duplicationDesc);
    QueryOutputColorInfo(g_duplicationDesc.DeviceName, g_outputIsHdr, g_sdrWhiteScale);
    g_lastColorCheckMs = nowMs;

    HRESULT hrDupl = S_OK;
    ComPtr<IDXGIOutput5> output5;
    if (SUCCEEDED(output.As(&output5)) && output5)
    {
        const DXGI_FORMAT formats[] = {
            DXGI_FORMAT_R16G16B16A16_FLOAT,
            DXGI_FORMAT_B8G8R8A8_UNORM
        };
        hrDupl = output5->DuplicateOutput1(g_device.Get(), 0, ARRAYSIZE(formats), formats, &g_duplication);
    }

    if (!g_duplication)
    {
        ComPtr<IDXGIOutput1> output1;
        if (FAILED(output.As(&output1)))
        {
            g_lastError.store(kErrDuplication);
            return false;
        }
        hrDupl = output1->DuplicateOutput(g_device.Get(), &g_duplication);
        if (FAILED(hrDupl))
        {
            if (hrDupl == DXGI_ERROR_DEVICE_REMOVED || hrDupl == DXGI_ERROR_DEVICE_RESET ||
                g_device->GetDeviceRemovedReason() != S_OK)
            {
                if (outDeviceLost) *outDeviceLost = true;
            }
            g_lastError.store(kErrDuplication);
            return false;
        }
    }

    g_duplicationOutputIndex = outputIndex;
    return true;
}

bool PumpDesktopMirror(UINT timeoutMs, bool* outDeviceLost = nullptr)
{
    if (!g_duplication) return false;

    DXGI_OUTDUPL_FRAME_INFO info = {};
    ComPtr<IDXGIResource> resource;
    HRESULT hr = g_duplication->AcquireNextFrame(timeoutMs, &info, &resource);
    if (hr == DXGI_ERROR_WAIT_TIMEOUT) return false;
    if (FAILED(hr))
    {
        g_duplication.Reset();
        g_duplicationOutputIndex = -1;
        g_hasDesktopFrame = false;
        if (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET ||
            (g_device && g_device->GetDeviceRemovedReason() != S_OK))
        {
            if (outDeviceLost) *outDeviceLost = true;
        }
        return false;
    }

    // Per DXGI Desktop Duplication spec: LastPresentTime == 0 means only pointer metadata changed
    // (no desktop image update at all). Skip immediately once we already have a desktop mirror!
    if (info.LastPresentTime.QuadPart == 0 && (g_hasDesktopFrame || info.AccumulatedFrames == 0))
    {
        g_duplication->ReleaseFrame();
        return false;
    }

    bool updated = false;
    g_lastDirtyRects.clear();
    g_fullDesktopDirty = true;

    ComPtr<ID3D11Texture2D> desktopTex;
    if (SUCCEEDED(resource.As(&desktopTex)) && desktopTex)
    {
        D3D11_TEXTURE2D_DESC desc = {};
        desktopTex->GetDesc(&desc);

        bool createdFresh = false;
        if (!g_desktopTex || g_desktopW != desc.Width || g_desktopH != desc.Height || g_desktopFormat != desc.Format)
        {
            g_desktopTex.Reset();
            D3D11_TEXTURE2D_DESC mirrorDesc = {};
            mirrorDesc.Width = desc.Width;
            mirrorDesc.Height = desc.Height;
            mirrorDesc.MipLevels = 1;
            mirrorDesc.ArraySize = 1;
            mirrorDesc.Format = desc.Format;
            mirrorDesc.SampleDesc.Count = 1;
            mirrorDesc.Usage = D3D11_USAGE_DEFAULT;
            mirrorDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            if (SUCCEEDED(g_device->CreateTexture2D(&mirrorDesc, nullptr, &g_desktopTex)))
            {
                g_desktopW = desc.Width;
                g_desktopH = desc.Height;
                g_desktopFormat = desc.Format;
                createdFresh = true;
            }
        }
        if (g_desktopTex)
        {
            bool didIncremental = false;
            bool zeroPixelChange = false;
            if (!createdFresh && g_hasDesktopFrame && info.TotalMetadataBufferSize > 0)
            {
                if (g_metaBuf.size() < info.TotalMetadataBufferSize)
                    g_metaBuf.resize(info.TotalMetadataBufferSize);

                UINT moveBytes = 0;
                HRESULT hrMove = g_duplication->GetFrameMoveRects(
                    (UINT)g_metaBuf.size(),
                    reinterpret_cast<DXGI_OUTDUPL_MOVE_RECT*>(g_metaBuf.data()),
                    &moveBytes);
                UINT moveCount = SUCCEEDED(hrMove) ? (moveBytes / sizeof(DXGI_OUTDUPL_MOVE_RECT)) : 0;

                std::vector<RECT> moveDestRects;
                if (SUCCEEDED(hrMove) && moveCount > 0)
                {
                    const auto* moves = reinterpret_cast<const DXGI_OUTDUPL_MOVE_RECT*>(g_metaBuf.data());
                    moveDestRects.reserve(moveCount);
                    for (UINT i = 0; i < moveCount; ++i)
                        moveDestRects.push_back(moves[i].DestinationRect);
                }

                UINT dirtyBytes = 0;
                HRESULT hrDirty = g_duplication->GetFrameDirtyRects(
                    (UINT)g_metaBuf.size(),
                    reinterpret_cast<RECT*>(g_metaBuf.data()),
                    &dirtyBytes);
                UINT dirtyCount = SUCCEEDED(hrDirty) ? (dirtyBytes / sizeof(RECT)) : 0;

                if (SUCCEEDED(hrMove) && SUCCEEDED(hrDirty))
                {
                    if (moveCount == 0 && dirtyCount == 0)
                    {
                        zeroPixelChange = true;
                    }
                    else
                    {
                        int offX = g_duplicationDesc.DesktopCoordinates.left;
                        int offY = g_duplicationDesc.DesktopCoordinates.top;
                        const RECT* rects = reinterpret_cast<const RECT*>(g_metaBuf.data());

                        g_lastDirtyRects.reserve(dirtyCount + moveCount);
                        uint64_t totalDirtyPx = 0;
                        uint64_t quarterScreen = ((uint64_t)g_desktopW * (uint64_t)g_desktopH) / 4;
                        for (UINT i = 0; i < dirtyCount; ++i)
                        {
                            int l = std::max(0, std::min((int)g_desktopW, (int)rects[i].left));
                            int t = std::max(0, std::min((int)g_desktopH, (int)rects[i].top));
                            int r = std::max(0, std::min((int)g_desktopW, (int)rects[i].right));
                            int b = std::max(0, std::min((int)g_desktopH, (int)rects[i].bottom));
                            if (r > l && b > t)
                            {
                                totalDirtyPx += (uint64_t)(r - l) * (uint64_t)(b - t);
                                RECT screenR = { l + offX, t + offY, r + offX, b + offY };
                                g_lastDirtyRects.push_back(screenR);
                            }
                        }
                        for (const RECT& mr : moveDestRects)
                        {
                            int l = std::max(0, std::min((int)g_desktopW, (int)mr.left));
                            int t = std::max(0, std::min((int)g_desktopH, (int)mr.top));
                            int r = std::max(0, std::min((int)g_desktopW, (int)mr.right));
                            int b = std::max(0, std::min((int)g_desktopH, (int)mr.bottom));
                            if (r > l && b > t)
                            {
                                RECT screenR = { l + offX, t + offY, r + offX, b + offY };
                                g_lastDirtyRects.push_back(screenR);
                            }
                        }

                        if (moveCount == 0 && totalDirtyPx > 0 && totalDirtyPx < quarterScreen)
                        {
                            for (UINT i = 0; i < dirtyCount; ++i)
                            {
                                int l = std::max(0, std::min((int)g_desktopW, (int)rects[i].left));
                                int t = std::max(0, std::min((int)g_desktopH, (int)rects[i].top));
                                int r = std::max(0, std::min((int)g_desktopW, (int)rects[i].right));
                                int b = std::max(0, std::min((int)g_desktopH, (int)rects[i].bottom));
                                if (r <= l || b <= t) continue;
                                D3D11_BOX box = { (UINT)l, (UINT)t, 0, (UINT)r, (UINT)b, 1 };
                                g_context->CopySubresourceRegion(g_desktopTex.Get(), 0, (UINT)l, (UINT)t, 0, desktopTex.Get(), 0, &box);
                            }
                            g_fullDesktopDirty = false;
                            didIncremental = true;
                        }
                        else if (!g_lastDirtyRects.empty())
                        {
                            // Even if we fall back to full CopyResource (e.g. MoveRects present),
                            // keep exact dirty/move rect tracking so untouched HUD/Dock skip drawing!
                            g_context->CopyResource(g_desktopTex.Get(), desktopTex.Get());
                            g_fullDesktopDirty = false;
                            didIncremental = true;
                        }
                    }
                }
            }

            if (zeroPixelChange)
            {
                g_duplication->ReleaseFrame();
                return false;
            }

            if (!didIncremental)
            {
                g_context->CopyResource(g_desktopTex.Get(), desktopTex.Get());
                g_fullDesktopDirty = true;
            }
            g_hasDesktopFrame = true;
            g_framesCaptured.fetch_add(1, std::memory_order_relaxed);
            updated = true;
        }
    }

    g_duplication->ReleaseFrame();
    return updated;
}

bool DoesDesktopUpdateTouchSurface(SwapSurface& s, int x, int y, int w, int h, bool desktopUpdated, double nowMs)
{
    if (!desktopUpdated) return false;
    if (g_fullDesktopDirty || !s.hasCropContent)
    {
        s.expectSelfEcho = false;
        return true;
    }
    int pl = x, pt = y, pr = x + w, pb = y + h;
    bool allowSelfEcho = s.expectSelfEcho && ((nowMs - s.lastPresentMs) < 150.0);
    bool sawSelfEcho = false;
    bool sawRealOverlap = false;
    for (const RECT& r : g_lastDirtyRects)
    {
        if (!(r.left < pr && r.right > pl && r.top < pb && r.bottom > pt))
            continue;
        // WDA_EXCLUDEFROMCAPTURE visuals still emit a 1-frame DWM dirty-rect echo matching their
        // own Present rect even though the captured desktop pixels beneath are identical.
        // Suppress that single self-echo once to break the infinite idle re-capture loop while
        // still immediately redrawing any real change extending beyond or recurring inside the panel.
        if (allowSelfEcho &&
            r.left >= s.lastPresentRect.left - 2 && r.right <= s.lastPresentRect.right + 2 &&
            r.top >= s.lastPresentRect.top - 2 && r.bottom <= s.lastPresentRect.bottom + 2)
        {
            sawSelfEcho = true;
            continue;
        }
        sawRealOverlap = true;
        break;
    }
    if (sawSelfEcho || sawRealOverlap)
        s.expectSelfEcho = false;
    return sawRealOverlap;
}

bool CreateSurfaceCropTex(SwapSurface& s, int capW, int capH, DXGI_FORMAT fmt)
{
    s.cropTex.Reset();
    s.cropSrv.Reset();
    s.cropFormat = DXGI_FORMAT_UNKNOWN;
    D3D11_TEXTURE2D_DESC cropDesc = {};
    cropDesc.Width = (UINT)std::max(1, capW);
    cropDesc.Height = (UINT)std::max(1, capH);
    cropDesc.MipLevels = 1;
    cropDesc.ArraySize = 1;
    cropDesc.Format = fmt;
    cropDesc.SampleDesc.Count = 1;
    cropDesc.Usage = D3D11_USAGE_DEFAULT;
    cropDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(g_device->CreateTexture2D(&cropDesc, nullptr, &s.cropTex))) return false;
    if (FAILED(g_device->CreateShaderResourceView(s.cropTex.Get(), nullptr, &s.cropSrv))) return false;
    s.cropFormat = fmt;
    s.hasCropContent = false;
    return true;
}

bool EnsureSwapSurface(
    SwapSurface& s,
    IDCompositionVisual3* parentVisual,
    int reqW, int reqH,
    int minCapW, int minCapH,
    int tileW, int tileH,
    bool* outDeviceLost = nullptr)
{
    int needW = std::max(1, reqW);
    int needH = std::max(1, reqH);

    if (!s.swapChain)
    {
        int capW = AlignUp(std::max(needW, minCapW), tileW);
        int capH = AlignUp(std::max(needH, minCapH), tileH);

        DXGI_SWAP_CHAIN_DESC1 scDesc = {};
        scDesc.Width = (UINT)capW;
        scDesc.Height = (UINT)capH;
        scDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        scDesc.BufferCount = 3;
        scDesc.SampleDesc.Count = 1;
        scDesc.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
        scDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        scDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;

        bool addedToParent = false;
        auto cleanupPartial = [&]() {
            if (addedToParent && parentVisual && s.visual)
                parentVisual->RemoveVisual(s.visual.Get());
            s.Reset();
        };

        HRESULT hrSc = g_dxgiFactory->CreateSwapChainForComposition(g_device.Get(), &scDesc, nullptr, &s.swapChain);
        if (FAILED(hrSc))
        {
            scDesc.BufferCount = 2;
            scDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            hrSc = g_dxgiFactory->CreateSwapChainForComposition(g_device.Get(), &scDesc, nullptr, &s.swapChain);
            if (FAILED(hrSc))
            {
                if (hrSc == DXGI_ERROR_DEVICE_REMOVED || hrSc == DXGI_ERROR_DEVICE_RESET ||
                    (g_device && g_device->GetDeviceRemovedReason() != S_OK))
                {
                    if (outDeviceLost) *outDeviceLost = true;
                }
                cleanupPartial();
                return false;
            }
        }

        ComPtr<ID3D11Texture2D> backBuffer;
        if (FAILED(s.swapChain->GetBuffer(0, __uuidof(ID3D11Texture2D), &backBuffer)) ||
            FAILED(g_device->CreateRenderTargetView(backBuffer.Get(), nullptr, &s.rtv)))
        {
            cleanupPartial();
            return false;
        }

        ComPtr<IDCompositionVisual2> visual2;
        if (FAILED(g_dcompDevice->CreateVisual(&visual2)) ||
            FAILED(visual2.As(&s.visual)) ||
            FAILED(s.visual->SetContent(s.swapChain.Get())))
        {
            cleanupPartial();
            return false;
        }
        s.visual->SetOpacity(0.0f);
        s.lastOpacity = 0.0f;

        if (parentVisual)
        {
            if (FAILED(parentVisual->AddVisual(s.visual.Get(), FALSE, nullptr)))
            {
                cleanupPartial();
                return false;
            }
            addedToParent = true;
        }

        s.capW = capW;
        s.capH = capH;
        DXGI_FORMAT initFmt = (g_desktopFormat != DXGI_FORMAT_UNKNOWN) ? g_desktopFormat : DXGI_FORMAT_B8G8R8A8_UNORM;
        if (!CreateSurfaceCropTex(s, capW, capH, initFmt))
        {
            cleanupPartial();
            return false;
        }
        return true;
    }

    if (needW > s.capW || needH > s.capH)
    {
        int nextCapW = AlignUp(std::max(needW, s.capW), tileW);
        int nextCapH = AlignUp(std::max(needH, s.capH), tileH);
        s.rtv.Reset();
        HRESULT hrResize = s.swapChain->ResizeBuffers(0, (UINT)nextCapW, (UINT)nextCapH, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        if (FAILED(hrResize))
        {
            if (hrResize == DXGI_ERROR_DEVICE_REMOVED || hrResize == DXGI_ERROR_DEVICE_RESET ||
                (g_device && g_device->GetDeviceRemovedReason() != S_OK))
            {
                if (outDeviceLost) *outDeviceLost = true;
            }
            return false;
        }
        s.capW = nextCapW;
        s.capH = nextCapH;
        ComPtr<ID3D11Texture2D> backBuffer;
        if (FAILED(s.swapChain->GetBuffer(0, __uuidof(ID3D11Texture2D), &backBuffer)) ||
            FAILED(g_device->CreateRenderTargetView(backBuffer.Get(), nullptr, &s.rtv)))
        {
            return false;
        }
        DXGI_FORMAT fmt = (g_desktopFormat != DXGI_FORMAT_UNKNOWN) ? g_desktopFormat : DXGI_FORMAT_B8G8R8A8_UNORM;
        if (!CreateSurfaceCropTex(s, nextCapW, nextCapH, fmt))
            return false;
    }

    return s.rtv != nullptr;
}

bool EnsureOverlaySlotCapacity(OverlaySlot& ov, int reqW, int reqH)
{
    int needW = std::max(4, reqW);
    int needH = std::max(4, reqH);
    if (ov.tex && needW <= ov.capW && needH <= ov.capH)
        return true;

    int nextCapW = AlignUp(std::max(needW, ov.capW), 64);
    int nextCapH = AlignUp(std::max(needH, ov.capH), 32);

    ComPtr<ID3D11Texture2D> nextTex;
    ComPtr<ID3D11ShaderResourceView> nextSrv;
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = (UINT)nextCapW;
    td.Height = (UINT)nextCapH;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DYNAMIC;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;

    if (FAILED(g_device->CreateTexture2D(&td, nullptr, &nextTex))) return false;
    if (FAILED(g_device->CreateShaderResourceView(nextTex.Get(), nullptr, &nextSrv))) return false;

    D3D11_MAPPED_SUBRESOURCE mr = {};
    if (SUCCEEDED(g_context->Map(nextTex.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mr)))
    {
        for (int y = 0; y < nextCapH; ++y)
            std::memset(reinterpret_cast<uint8_t*>(mr.pData) + (size_t)y * mr.RowPitch, 0, (size_t)nextCapW * 4);
        g_context->Unmap(nextTex.Get(), 0);
    }

    ov.tex = nextTex;
    ov.srv = nextSrv;
    ov.capW = nextCapW;
    ov.capH = nextCapH;
    return true;
}

void UploadOverlaySlotToGpu(OverlaySlot& ov, const std::vector<uint8_t>& bgra, int w, int h)
{
    if (w <= 0 || h <= 0 || bgra.size() < (size_t)w * (size_t)h * 4)
        return;
    if (!EnsureOverlaySlotCapacity(ov, w, h))
        return;

    D3D11_MAPPED_SUBRESOURCE mr = {};
    if (SUCCEEDED(g_context->Map(ov.tex.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mr)))
    {
        size_t rowBytes = (size_t)w * 4;
        for (int y = 0; y < h; ++y)
        {
            uint8_t* dst = reinterpret_cast<uint8_t*>(mr.pData) + (size_t)y * mr.RowPitch;
            std::memcpy(dst, bgra.data() + (size_t)y * rowBytes, rowBytes);
            if (ov.capW > w)
                std::memset(dst + rowBytes, 0, (size_t)(ov.capW - w) * 4);
        }
        if (ov.capH > h)
        {
            uint8_t* dst = reinterpret_cast<uint8_t*>(mr.pData) + (size_t)h * mr.RowPitch;
            std::memset(dst, 0, (size_t)ov.capW * 4);
        }
        g_context->Unmap(ov.tex.Get(), 0);
        ov.activeW = w;
        ov.activeH = h;
    }
}

void UpdateSurfaceCrop(SwapSurface& s, int screenX, int screenY, int w, int h)
{
    if (!g_hasDesktopFrame || !g_desktopTex || w <= 0 || h <= 0 || s.capW <= 0 || s.capH <= 0)
        return;

    DXGI_FORMAT neededFmt = (g_desktopFormat != DXGI_FORMAT_UNKNOWN) ? g_desktopFormat : DXGI_FORMAT_B8G8R8A8_UNORM;
    if (!s.cropTex || s.cropFormat != neededFmt)
    {
        if (!CreateSurfaceCropTex(s, s.capW, s.capH, neededFmt))
            return;
    }

    int srcLeft = screenX - g_duplicationDesc.DesktopCoordinates.left;
    int srcTop = screenY - g_duplicationDesc.DesktopCoordinates.top;
    int srcRight = srcLeft + w;
    int srcBottom = srcTop + h;

    int clLeft = std::max(0, std::min((int)g_desktopW, srcLeft));
    int clTop = std::max(0, std::min((int)g_desktopH, srcTop));
    int clRight = std::max(0, std::min((int)g_desktopW, srcRight));
    int clBottom = std::max(0, std::min((int)g_desktopH, srcBottom));

    if (clRight <= clLeft || clBottom <= clTop)
    {
        s.hasCropContent = false;
        return;
    }

    UINT dstX = (UINT)(clLeft - srcLeft);
    UINT dstY = (UINT)(clTop - srcTop);
    D3D11_BOX box = {};
    box.left = (UINT)clLeft;
    box.top = (UINT)clTop;
    box.front = 0;
    box.right = (UINT)clRight;
    box.bottom = (UINT)clBottom;
    box.back = 1;

    g_context->CopySubresourceRegion(s.cropTex.Get(), 0, dstX, dstY, 0, g_desktopTex.Get(), 0, &box);

    float invCapW = 1.0f / (float)s.capW;
    float invCapH = 1.0f / (float)s.capH;
    s.validMinU = ((float)dstX + 0.5f) * invCapW;
    s.validMinV = ((float)dstY + 0.5f) * invCapH;
    s.validMaxU = ((float)(dstX + (clRight - clLeft)) - 0.5f) * invCapW;
    s.validMaxV = ((float)(dstY + (clBottom - clTop)) - 0.5f) * invCapH;
    if (s.validMaxU < s.validMinU) s.validMaxU = s.validMinU;
    if (s.validMaxV < s.validMinV) s.validMaxV = s.validMinV;
    s.hasCropContent = true;
}

void CreateLumaRing(LumaProbeRing& ring)
{
    if (!g_psLuma || ring.tex) return;
    D3D11_TEXTURE2D_DESC ld = {};
    ld.Width = kLumaW;
    ld.Height = kLumaH;
    ld.MipLevels = 1;
    ld.ArraySize = 1;
    ld.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    ld.SampleDesc.Count = 1;
    ld.Usage = D3D11_USAGE_DEFAULT;
    ld.BindFlags = D3D11_BIND_RENDER_TARGET;
    if (SUCCEEDED(g_device->CreateTexture2D(&ld, nullptr, &ring.tex)))
    {
        g_device->CreateRenderTargetView(ring.tex.Get(), nullptr, &ring.rtv);
        ld.Usage = D3D11_USAGE_STAGING;
        ld.BindFlags = 0;
        ld.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        g_device->CreateTexture2D(&ld, nullptr, &ring.staging[0]);
        g_device->CreateTexture2D(&ld, nullptr, &ring.staging[1]);
    }
}

void ProbeLumaRingAsync(
    LumaProbeRing& ring,
    bool hasCropContent,
    ID3D11ShaderResourceView* cropSrv,
    ID3D11Buffer* cbuf,
    std::atomic<float>& outLuma,
    double nowMs)
{
    if (!hasCropContent || !g_psLuma || !ring.rtv || !ring.staging[0] || !ring.staging[1] || !cropSrv || !cbuf)
        return;

    int readIdx = 1 - ring.writeIdx;
    if (ring.pending[readIdx])
    {
        D3D11_MAPPED_SUBRESOURCE mr = {};
        HRESULT hr = g_context->Map(ring.staging[readIdx].Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mr);
        if (SUCCEEDED(hr))
        {
            float samples[kLumaW * kLumaH];
            int count = 0;
            for (int y = 0; y < kLumaH; ++y)
            {
                const uint8_t* row = reinterpret_cast<const uint8_t*>(mr.pData) + (size_t)y * mr.RowPitch;
                for (int x = 0; x < kLumaW; ++x)
                    samples[count++] = (float)row[x * 4] / 255.0f;
            }
            g_context->Unmap(ring.staging[readIdx].Get(), 0);
            ring.pending[readIdx] = false;

            std::sort(samples, samples + count);
            int start = (count * 3) / 10;
            int end = std::max(start + 1, (count * 17) / 20);
            float sum = 0.0f;
            for (int i = start; i < end; ++i) sum += samples[i];
            float luma = ClampF(sum / (float)(end - start), 0.0f, 1.0f);
            outLuma.store(luma, std::memory_order_relaxed);
        }
    }

    bool firstProbe = (outLuma.load(std::memory_order_relaxed) < 0.0f);
    if (!firstProbe && (nowMs - ring.lastProbeMs) < 90.0) return;
    if (ring.pending[ring.writeIdx]) return;
    ring.lastProbeMs = nowMs;

    D3D11_VIEWPORT lvp = { 0.0f, 0.0f, (float)kLumaW, (float)kLumaH, 0.0f, 1.0f };
    g_context->RSSetViewports(1, &lvp);
    g_context->OMSetRenderTargets(1, ring.rtv.GetAddressOf(), nullptr);
    g_context->PSSetShader(g_psLuma.Get(), nullptr, 0);
    g_context->PSSetConstantBuffers(0, 1, &cbuf);
    g_context->PSSetShaderResources(0, 1, &cropSrv);
    g_context->PSSetSamplers(0, 1, g_sampler.GetAddressOf());
    g_context->Draw(3, 0);

    ID3D11ShaderResourceView* nullSrv[1] = { nullptr };
    g_context->PSSetShaderResources(0, 1, nullSrv);
    g_context->CopyResource(ring.staging[ring.writeIdx].Get(), ring.tex.Get());
    ring.pending[ring.writeIdx] = true;
    ring.writeIdx = readIdx;
}

void SetSurfaceOpacity(SwapSurface& s, float opacity, bool& dcompNeedsCommit)
{
    if (!s.visual) return;
    if (std::fabs(opacity - s.lastOpacity) > 0.001f)
    {
        s.visual->SetOpacity(opacity);
        s.lastOpacity = opacity;
        dcompNeedsCommit = true;
    }
}

void UpdateSurfacePlacement(
    SwapSurface& s, bool stageMode, int stageOriginX, int stageOriginY,
    int screenX, int screenY, int w, int h, bool& dcompNeedsCommit)
{
    if (!s.visual) return;
    if (stageMode)
    {
        float offX = (float)(screenX - stageOriginX);
        float offY = (float)(screenY - stageOriginY);
        if (offX != s.lastOffsetX || offY != s.lastOffsetY)
        {
            s.visual->SetOffsetX(offX);
            s.visual->SetOffsetY(offY);
            s.lastOffsetX = offX;
            s.lastOffsetY = offY;
            dcompNeedsCommit = true;
        }
    }
    if (w != s.lastClipW || h != s.lastClipH)
    {
        D2D_RECT_F clip = { 0.0f, 0.0f, (float)std::max(1, w), (float)std::max(1, h) };
        s.visual->SetClip(clip);
        s.lastClipW = w;
        s.lastClipH = h;
        dcompNeedsCommit = true;
    }
}

bool CreatePanelGpuResources(RenderPanelObj& p, int reqW, int reqH, float dpiScale)
{
    ComPtr<IDCompositionVisual2> root2;
    if (FAILED(g_dcompDevice->CreateVisual(&root2))) return false;
    if (FAILED(root2.As(&p.rootVisual))) return false;
    p.rootVisual->SetOpacity(0.0f);
    p.lastCommittedOpacity = 0.0f;

    int minCapW = 0, minCapH = 0;
    ComputeSwapCapacity(reqW, reqH, dpiScale, minCapW, minCapH);
    if (!EnsureSwapSurface(p.hudSurf, p.rootVisual.Get(), reqW, reqH, minCapW, minCapH, 64, 32))
        return false;

    bool dummyCommit = false;
    UpdateSurfacePlacement(p.hudSurf, p.stageMode, p.stageOriginX, p.stageOriginY, p.curX, p.curY, reqW, reqH, dummyCommit);
    SetSurfaceOpacity(p.hudSurf, 1.0f, dummyCommit);

    if (!EnsureOverlaySlotCapacity(p.hudOverlay, p.hudSurf.capW, p.hudSurf.capH))
        return false;

    D3D11_BUFFER_DESC cbDesc = {};
    cbDesc.ByteWidth = sizeof(CbLayout);
    cbDesc.Usage = D3D11_USAGE_DYNAMIC;
    cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    cbDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    if (FAILED(g_device->CreateBuffer(&cbDesc, nullptr, &p.cbuffer))) return false;
    if (FAILED(g_device->CreateBuffer(&cbDesc, nullptr, &p.dockCbuffer))) return false;

    CreateLumaRing(p.hudLuma);
    return true;
}

HWND ResolveZAnchor(const RenderPanelObj& p)
{
    if (p.ownerHwnd && IsWindow(p.ownerHwnd)) return p.ownerHwnd;
    if (p.contentHwnd && IsWindow(p.contentHwnd)) return p.contentHwnd;
    return nullptr;
}

void ReassertPanelZOrder(RenderPanelObj& p)
{
    if (!p.hwnd || p.externalHwnd) return;
    SetWindowDisplayAffinity(p.hwnd, WDA_EXCLUDEFROMCAPTURE);
    HWND anchor = ResolveZAnchor(p);
    if (anchor)
        SetWindowPos(p.hwnd, anchor, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    else
        SetWindowPos(p.hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}

void ApplyPanelBoundsOnRenderThread(RenderPanelObj& p, int reqX, int reqY, int reqW, int reqH, bool& deviceLost)
{
    int w = std::max(1, reqW);
    int h = std::max(1, reqH);
    bool moved = (reqX != p.curX || reqY != p.curY);
    bool resized = (w != p.curW || h != p.curH);
    if (!moved && !resized) return;

    if (!p.externalHwnd && p.hwnd)
    {
        HWND anchor = ResolveZAnchor(p);
        UINT flags = SWP_NOACTIVATE | (anchor ? 0u : SWP_NOZORDER);
        if (!moved) flags |= SWP_NOMOVE;
        if (!resized) flags |= SWP_NOSIZE;
        SetWindowPos(p.hwnd, anchor, reqX, reqY, w, h, flags);
    }

    if (resized && p.hudSurf.swapChain && (w > p.hudSurf.capW || h > p.hudSurf.capH))
    {
        EnsureSwapSurface(p.hudSurf, p.rootVisual.Get(), w, h, p.hudSurf.capW, p.hudSurf.capH, 64, 32, &deviceLost);
        if (deviceLost) return;
    }

    p.curX = reqX;
    p.curY = reqY;
    p.curW = w;
    p.curH = h;

    int newAdapter = p.adapterIndex, newOut = p.outputIndex;
    if (FindOutputForPoint(p.curX + p.curW / 2, p.curY + p.curH / 2, newAdapter, newOut))
    {
        if (newAdapter >= 0 && g_deviceAdapterIndex >= 0 && newAdapter != g_deviceAdapterIndex)
        {
            // Panel moved onto a monitor attached to a different GPU adapter (e.g. iGPU <-> dGPU).
            // Trigger clean device recovery so D3D11 + DXGI duplication migrate seamlessly.
            p.adapterIndex = newAdapter;
            p.outputIndex = newOut;
            if (p.shared)
            {
                p.shared->diagAdapter.store(newAdapter, std::memory_order_relaxed);
                p.shared->diagOutput.store(newOut, std::memory_order_relaxed);
            }
            deviceLost = true;
            return;
        }
        if (newAdapter == g_deviceAdapterIndex && newOut != p.outputIndex)
        {
            p.outputIndex = newOut;
            if (p.shared) p.shared->diagOutput.store(newOut, std::memory_order_relaxed);
            EnsureDuplication(newOut, &deviceLost);
        }
    }
}

void PushScreenRipple(RenderPanelObj& p, float screenX, float screenY, float amp)
{
    int slot = 0;
    float oldestAge = -1.0f;
    for (int i = 0; i < 4; ++i)
    {
        if (!p.ripples[i].active) { slot = i; break; }
        if (p.ripples[i].age > oldestAge) { oldestAge = p.ripples[i].age; slot = i; }
    }
    p.ripples[slot] = { screenX, screenY, 0.0f, amp, true };
}

bool PointNearRect(float px, float py, int rx, int ry, int rw, int rh, float pad)
{
    return px >= (float)rx - pad && px <= (float)(rx + rw) + pad &&
           py >= (float)ry - pad && py <= (float)(ry + rh) + pad;
}

bool RippleTouchesRect(const RenderPanelObj& p, int rx, int ry, int rw, int rh, float dpi)
{
    float reach = 235.0f * dpi * kRippleDuration + 90.0f * dpi;
    float reach2 = reach * reach;
    for (const auto& r : p.ripples)
    {
        if (!r.active) continue;
        float cx = ClampF(r.screenX, (float)rx, (float)(rx + rw));
        float cy = ClampF(r.screenY, (float)ry, (float)(ry + rh));
        float dx = r.screenX - cx;
        float dy = r.screenY - cy;
        if (dx * dx + dy * dy <= reach2) return true;
    }
    return false;
}

bool DrawGlassPass(
    RenderPanelObj& p,
    SwapSurface& surf,
    ID3D11Buffer* cbuf,
    const CbLayout& cb,
    int vpScreenX, int vpScreenY,
    int vpW, int vpH,
    double nowMs,
    bool& dcompNeedsCommit,
    bool& deviceLost)
{
    if (!surf.rtv || !surf.swapChain || !cbuf) return false;

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    if (SUCCEEDED(g_context->Map(cbuf, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped)))
    {
        std::memcpy(mapped.pData, &cb, sizeof(cb));
        g_context->Unmap(cbuf, 0);
    }

    D3D11_VIEWPORT vp = { 0.0f, 0.0f, (float)vpW, (float)vpH, 0.0f, 1.0f };
    g_context->RSSetViewports(1, &vp);
    g_context->OMSetRenderTargets(1, surf.rtv.GetAddressOf(), nullptr);
    float clear[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
    g_context->ClearRenderTargetView(surf.rtv.Get(), clear);

    g_context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    g_context->VSSetShader(g_vs.Get(), nullptr, 0);
    g_context->PSSetShader(g_ps.Get(), nullptr, 0);
    g_context->PSSetConstantBuffers(0, 1, &cbuf);
    ID3D11ShaderResourceView* srvs[3] = {
        surf.cropSrv.Get(),
        p.hudOverlay.srv.Get(),
        p.dockOverlay.srv.Get()
    };
    g_context->PSSetShaderResources(0, 3, srvs);
    g_context->PSSetSamplers(0, 1, g_sampler.GetAddressOf());
    g_context->Draw(3, 0);

    ID3D11ShaderResourceView* nullSrvs[3] = { nullptr, nullptr, nullptr };
    g_context->PSSetShaderResources(0, 3, nullSrvs);

    HRESULT hrPresent = surf.swapChain->Present(0, 0);
    if (hrPresent == DXGI_ERROR_DEVICE_REMOVED || hrPresent == DXGI_ERROR_DEVICE_RESET)
    {
        deviceLost = true;
        return false;
    }

    p.framesPresented++;
    if (p.shared) p.shared->diagPresented.store(p.framesPresented, std::memory_order_relaxed);
    surf.expectSelfEcho = true;
    surf.lastPresentMs = nowMs;
    surf.lastPresentRect = { vpScreenX, vpScreenY, vpScreenX + vpW, vpScreenY + vpH };

    UpdateSurfacePlacement(surf, p.stageMode, p.stageOriginX, p.stageOriginY, vpScreenX, vpScreenY, vpW, vpH, dcompNeedsCommit);
    return true;
}

bool RenderOnePanelLockFree(RenderPanelObj& p, double nowMs, float dtSeconds, bool desktopUpdated, bool& dcompNeedsCommit, bool& deviceLost)
{
    if (!p.hudSurf.rtv || !p.shared) return false;
    if (p.hwnd && !IsWindow(p.hwnd)) return false;

    int reqStageX, reqStageY;
    int reqX, reqY, reqW, reqH;
    int marginL, marginT, marginR, marginB;
    float dpiScale, cornerRadiusPx, manualSqX, manualSqY;
    float refractDip, bevelDip, chromatic, frost, specular, bodyTint, lightness, mergeRadiusDip;
    float hudPtrX, hudPtrY, hudPtrIntensity;
    float dockPtrX, dockPtrY, dockPtrIntensity;
    float targetOpacity, maxOpacity, opacityStepPerMs;
    bool hudDirty, dockDirty, boundsChanged;

    bool spawnHudRip = false; float hudRipX = 0.0f, hudRipY = 0.0f;
    bool spawnDockRip = false; float dockRipX = 0.0f, dockRipY = 0.0f;
    bool hasNewHudOverlay = false; int newHudOvW = 0, newHudOvH = 0;
    bool hasNewDockOverlay = false; int newDockOvW = 0, newDockOvH = 0;

    bool hasSpringCmd = false, springSnap = false;
    float cmdTargetCx = 0, cmdTargetCy = 0, cmdTargetW = 0, cmdTargetH = 0;
    bool hasDragCmd = false, cmdDragging = false;
    float cmdGrabOffX = 0, cmdGrabOffY = 0, cmdMinCx = 0, cmdMinCy = 0, cmdMaxCx = 0, cmdMaxCy = 0;
    bool hasClampCmd = false;
    float cmdClampMinCx = 0, cmdClampMinCy = 0, cmdClampMaxCx = 0, cmdClampMaxCy = 0;
    float sqImpX = 0, sqImpY = 0;

    bool hasDockConfigCmd = false;
    bool cmdDockEnabled = false;
    int cmdDockX = 0, cmdDockY = 0, cmdDockW = 0, cmdDockH = 0;
    int cmdDockML = 0, cmdDockMT = 0, cmdDockMR = 0, cmdDockMB = 0;
    float cmdDockCornerRad = 0.0f;

    bool hasDockSelectCmd = false;
    float cmdDockLocalCx = 0.0f, cmdDockLocalCy = 0.0f, cmdDockTabW = 64.0f, cmdDockTabH = 0.0f;
    bool cmdDockSnap = true;
    bool edgeDockEnabled = true;
    float edgeSmoothKDip = 24.0f, edgeDetachDip = 36.0f, edgeSnapDip = 24.0f;
    bool edgeAutoHide = false, edgeRevealed = true;
    bool hasEdgeSnapCmd = false;
    int cmdSnapEdge = 0;

    {
        std::lock_guard<std::mutex> lock(g_mutex);
        PanelSharedState& st = *p.shared;
        reqStageX = st.stageOriginX; reqStageY = st.stageOriginY;
        reqX = st.x; reqY = st.y; reqW = st.width; reqH = st.height;
        marginL = st.marginL; marginT = st.marginT; marginR = st.marginR; marginB = st.marginB;
        dpiScale = st.dpiScale; cornerRadiusPx = st.cornerRadiusPx;
        manualSqX = st.squashX; manualSqY = st.squashY;
        refractDip = st.refractStrengthDip; bevelDip = st.bevelWidthDip;
        chromatic = st.chromatic; frost = st.frost;
        specular = st.specular; bodyTint = st.bodyTint; lightness = st.lightness;
        mergeRadiusDip = st.mergeRadiusDip;
        edgeDockEnabled = st.edgeDockEnabled;
        edgeSmoothKDip = st.edgeSmoothKDip;
        edgeDetachDip = st.edgeDetachDip;
        edgeSnapDip = st.edgeSnapDip;
        edgeAutoHide = st.edgeAutoHide;
        edgeRevealed = st.edgeRevealed;
        if (st.hasEdgeSnapCmd)
        {
            hasEdgeSnapCmd = true;
            cmdSnapEdge = st.cmdSnapEdge;
            st.hasEdgeSnapCmd = false;
        }
        hudPtrX = st.hudPtrX; hudPtrY = st.hudPtrY; hudPtrIntensity = st.hudPtrIntensity;
        dockPtrX = st.dockPtrX; dockPtrY = st.dockPtrY; dockPtrIntensity = st.dockPtrIntensity;
        targetOpacity = st.targetOpacity; maxOpacity = st.maxOpacity; opacityStepPerMs = st.opacityStepPerMs;
        hudDirty = st.dirty;
        dockDirty = st.dockDirty;
        boundsChanged = st.boundsDirty;

        if (st.hasSpringCmd)
        {
            hasSpringCmd = true; springSnap = st.springSnap;
            cmdTargetCx = st.cmdTargetCx; cmdTargetCy = st.cmdTargetCy;
            cmdTargetW = st.cmdTargetW; cmdTargetH = st.cmdTargetH;
            st.hasSpringCmd = false;
        }
        if (st.hasDragCmd)
        {
            hasDragCmd = true; cmdDragging = st.cmdDragging;
            cmdGrabOffX = st.cmdGrabOffX; cmdGrabOffY = st.cmdGrabOffY;
            cmdMinCx = st.cmdMinCx; cmdMinCy = st.cmdMinCy;
            cmdMaxCx = st.cmdMaxCx; cmdMaxCy = st.cmdMaxCy;
            st.hasDragCmd = false;
        }
        if (st.hasClampCmd)
        {
            hasClampCmd = true;
            cmdClampMinCx = st.cmdClampMinCx; cmdClampMinCy = st.cmdClampMinCy;
            cmdClampMaxCx = st.cmdClampMaxCx; cmdClampMaxCy = st.cmdClampMaxCy;
            st.hasClampCmd = false;
        }
        if (st.pendingSqImpX != 0.0f || st.pendingSqImpY != 0.0f)
        {
            sqImpX = st.pendingSqImpX; sqImpY = st.pendingSqImpY;
            st.pendingSqImpX = 0.0f; st.pendingSqImpY = 0.0f;
        }
        if (st.hasPendingHudRip)
        {
            spawnHudRip = true; hudRipX = st.pendingHudRipX; hudRipY = st.pendingHudRipY;
            st.hasPendingHudRip = false;
        }
        if (st.hasPendingDockRip)
        {
            spawnDockRip = true; dockRipX = st.pendingDockRipX; dockRipY = st.pendingDockRipY;
            st.hasPendingDockRip = false;
        }
        if (st.hasDockConfigCmd)
        {
            hasDockConfigCmd = true;
            cmdDockEnabled = st.dockEnabled;
            cmdDockX = st.dockX; cmdDockY = st.dockY; cmdDockW = st.dockW; cmdDockH = st.dockH;
            cmdDockML = st.dockMarginL; cmdDockMT = st.dockMarginT;
            cmdDockMR = st.dockMarginR; cmdDockMB = st.dockMarginB;
            cmdDockCornerRad = st.dockCornerRadiusPx;
            st.hasDockConfigCmd = false;
        }
        if (st.hasDockSelectCmd)
        {
            hasDockSelectCmd = true;
            cmdDockLocalCx = st.cmdDockLocalCx;
            cmdDockLocalCy = st.cmdDockLocalCy;
            cmdDockTabW = st.cmdDockTabW;
            cmdDockTabH = st.cmdDockTabH;
            cmdDockSnap = st.cmdDockSnap;
            st.hasDockSelectCmd = false;
        }
        if (st.overlayDirty)
        {
            hasNewHudOverlay = true;
            newHudOvW = st.pendingOverlayW;
            newHudOvH = st.pendingOverlayH;
            p.hudOverlay.uploadScratch.swap(st.pendingOverlayBgra);
            st.overlayDirty = false;
        }
        if (st.dockOverlayDirty)
        {
            hasNewDockOverlay = true;
            newDockOvW = st.pendingDockOverlayW;
            newDockOvH = st.pendingDockOverlayH;
            p.dockOverlay.uploadScratch.swap(st.pendingDockOverlayBgra);
            st.dockOverlayDirty = false;
        }
        st.dirty = false;
        st.dockDirty = false;
        st.boundsDirty = false;
    }

    float dpi = dpiScale > 0.25f ? dpiScale : 1.0f;
    if (p.stageOriginX != reqStageX || p.stageOriginY != reqStageY)
    {
        p.stageOriginX = reqStageX;
        p.stageOriginY = reqStageY;
        p.hudSurf.lastOffsetX = -999999.0f;
        p.dockSurf.lastOffsetX = -999999.0f;
        p.fusionSurf.lastOffsetX = -999999.0f;
        hudDirty = true;
        dockDirty = true;
    }

    if (hasNewHudOverlay)
    {
        UploadOverlaySlotToGpu(p.hudOverlay, p.hudOverlay.uploadScratch, newHudOvW, newHudOvH);
        hudDirty = true;
    }
    if (hasNewDockOverlay)
    {
        UploadOverlaySlotToGpu(p.dockOverlay, p.dockOverlay.uploadScratch, newDockOvW, newDockOvH);
        dockDirty = true;
    }

    // Apply Dock config BEFORE tab select / ripples so coordinates are current
    bool dockVisibilityChanged = false;
    if (hasDockConfigCmd)
    {
        bool prevEnabled = p.dockEnabled;
        p.dockEnabled = cmdDockEnabled && p.stageMode && cmdDockW > 0 && cmdDockH > 0;
        if (p.dockEnabled)
        {
            if (cmdDockX != p.dockX || cmdDockY != p.dockY || cmdDockW != p.dockW || cmdDockH != p.dockH)
                p.dockSurf.hasCropContent = false;
            p.dockX = cmdDockX; p.dockY = cmdDockY; p.dockW = cmdDockW; p.dockH = cmdDockH;
            p.dockMarginL = std::max(0, cmdDockML); p.dockMarginT = std::max(0, cmdDockMT);
            p.dockMarginR = std::max(0, cmdDockMR); p.dockMarginB = std::max(0, cmdDockMB);
            p.dockCornerRadiusPx = std::max(0.0f, cmdDockCornerRad);
        }
        if (prevEnabled != p.dockEnabled) dockVisibilityChanged = true;
        dockDirty = true;
    }

    float dockPillW = (float)std::max(4, p.dockW - p.dockMarginL - p.dockMarginR);
    float dockPillH = (float)std::max(4, p.dockH - p.dockMarginT - p.dockMarginB);
    float dockPillHalfW = dockPillW * 0.5f;
    float dockPillHalfH = dockPillH * 0.5f;
    float dockPillLeftScreen = (float)(p.dockX + p.dockMarginL);
    float dockPillTopScreen = (float)(p.dockY + p.dockMarginT);
    float dockPillCenterScreenX = dockPillLeftScreen + dockPillHalfW;
    float dockPillCenterScreenY = dockPillTopScreen + dockPillHalfH;

    if (hasDockSelectCmd)
    {
        if (cmdDockTabH <= 0.5f)
        {
            p.dockHasDrop = false;
            p.dockSatRad = 0.0f;
            p.dockAnimT = 10.0f;
        }
        else
        {
            float clampedW = std::max(32.0f * dpi, cmdDockTabW);
            float clampedH = std::max(12.0f * dpi, cmdDockTabH);
            float dropY = (cmdDockLocalCy > 0.5f) ? cmdDockLocalCy : dockPillHalfH;
            if (cmdDockSnap || !p.dockHasDrop)
            {
                p.dockDropX = p.dockFromX = p.dockTargetX = cmdDockLocalCx;
                p.dockDropY = dropY;
                p.dockDropW = p.dockFromW = p.dockTargetW = clampedW;
                p.dockDropH = clampedH;
                p.dockAnimT = 10.0f;
                p.dockSatRad = 0.0f;
                p.dockSatAge = 10.0f;
                p.dockHasDrop = true;
            }
            else
            {
                p.dockFromX = p.dockDropX;
                p.dockFromW = p.dockDropW;
                p.dockDropY = dropY;
                p.dockTargetX = cmdDockLocalCx;
                p.dockTargetW = clampedW;
                p.dockDropH = clampedH;
                p.dockAnimT = 0.0f;
                if (std::fabs(cmdDockLocalCx - p.dockFromX) > 65.0f * dpi)
                {
                    p.dockSatX = p.dockFromX;
                    p.dockSatRad = std::min(12.0f * dpi, clampedH * 0.36f);
                    p.dockSatAge = 0.0f;
                }
                if (p.dockEnabled)
                {
                    PushScreenRipple(p, dockPillLeftScreen + cmdDockLocalCx, dockPillTopScreen + dropY, 0.90f);
                }
            }
        }
        dockDirty = true;
    }

    // --- Native 160Hz Compositor-Locked C++ HUD Physics Springs ---
    if (hasSpringCmd)
    {
        p.useNativePhysics = true;
        if (cmdTargetH <= 64.0f * dpi && cmdTargetW >= 120.0f * dpi)
        {
            p.collapsedHorizW = cmdTargetW;
            p.collapsedHorizH = cmdTargetH;
        }
        if (springSnap)
        {
            p.curCx = p.targetCx = cmdTargetCx;
            p.curCy = p.targetCy = cmdTargetCy;
            p.curPillW = p.targetPillW = std::max(16.0f, cmdTargetW);
            p.curPillH = p.targetPillH = std::max(16.0f, cmdTargetH);
            p.velX = p.velY = p.velW = p.velH = 0.0f;
            p.sqX = p.sqY = 1.0f;
            p.vSqX = p.vSqY = 0.0f;
            p.dragging = false;
        }
        else
        {
            if (!p.dragging)
            {
                p.targetCx = cmdTargetCx;
                p.targetCy = cmdTargetCy;
            }
            p.targetPillW = std::max(16.0f, cmdTargetW);
            p.targetPillH = std::max(16.0f, cmdTargetH);
        }
        hudDirty = true;
    }
    if (hasDragCmd)
    {
        p.useNativePhysics = true;
        p.dragging = cmdDragging;
        if (cmdDragging)
        {
            p.grabOffX = cmdGrabOffX;
            p.grabOffY = cmdGrabOffY;
            p.minCx = cmdMinCx; p.minCy = cmdMinCy;
            p.maxCx = cmdMaxCx; p.maxCy = cmdMaxCy;
            POINT startPt = {};
            if (GetCursorPos(&startPt))
            {
                p.dockPullOriginX = (float)startPt.x;
                p.dockPullOriginY = (float)startPt.y;
            }
        }
        hudDirty = true;
    }
    if (hasClampCmd)
    {
        p.minCx = cmdClampMinCx; p.minCy = cmdClampMinCy;
        p.maxCx = cmdClampMaxCx; p.maxCy = cmdClampMaxCy;
    }
    if (sqImpX != 0.0f || sqImpY != 0.0f)
    {
        p.useNativePhysics = true;
        p.vSqX += sqImpX;
        p.vSqY += sqImpY;
        hudDirty = true;
    }

    bool physMoving = false;
    float activeSqX = manualSqX;
    float activeSqY = manualSqY;

    float targetPtrX = p.ptrScreenX;
    float targetPtrY = p.ptrScreenY;
    float targetPtrAlpha = 0.0f;
    bool dragPtrActive = false;

    if (p.useNativePhysics)
    {
        auto refreshEdgeMonitor = [&](float sx, float sy) {
            POINT mp = { (LONG)std::lround(sx), (LONG)std::lround(sy) };
            HMONITOR hm = MonitorFromPoint(mp, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = {};
            mi.cbSize = sizeof(mi);
            if (hm && GetMonitorInfoW(hm, &mi))
            {
                p.edgeMonRect = mi.rcMonitor;
                p.edgeWorkRect = mi.rcWork;
            }
        };

        float halfWCur = p.curPillW * 0.5f;
        float halfHCur = p.curPillH * 0.5f;
        float horizW = (p.collapsedHorizW > 100.0f * dpi) ? p.collapsedHorizW : (174.0f * dpi);
        float horizH = (p.collapsedHorizH > 32.0f * dpi) ? p.collapsedHorizH : (46.0f * dpi);
        float vertW = 58.0f * dpi;
        float vertH = 126.0f * dpi;
        float detachPx = ClampF(edgeDetachDip, 20.0f, 96.0f) * dpi;
        float snapPx = ClampF(edgeSnapDip, 8.0f, std::max(10.0f, edgeDetachDip - 6.0f)) * dpi;
        float smoothKPx = ClampF(edgeSmoothKDip, 10.0f, 44.0f) * dpi;

        if (!edgeDockEnabled)
        {
            p.dockedEdge = 0;
            p.edgePullRatio = 0.0f;
        }
        else if (hasEdgeSnapCmd)
        {
            refreshEdgeMonitor(p.curCx, p.curCy);
            float lw = (float)p.edgeMonRect.left;
            float rw = (float)p.edgeMonRect.right;
            float tw = (float)p.edgeMonRect.top;
            float bw = (float)p.edgeWorkRect.bottom;
            p.dockedEdge = (cmdSnapEdge >= 1 && cmdSnapEdge <= 4) ? cmdSnapEdge : 0;
            p.edgePullRatio = 0.0f;

            bool isExpandedNow = (p.targetPillW >= 280.0f * dpi && p.targetPillH >= 140.0f * dpi);
            if (!isExpandedNow)
            {
                if (p.dockedEdge == 3 || p.dockedEdge == 4)
                {
                    p.targetPillW = vertW;
                    p.targetPillH = vertH;
                }
                else
                {
                    p.targetPillW = horizW;
                    p.targetPillH = horizH;
                }
            }
            float snapHW = p.targetPillW * 0.5f;
            float snapHH = p.targetPillH * 0.5f;

            if (p.dockedEdge != 0)
            {
                p.visualEdge = p.dockedEdge;
                if (p.dockedEdge == 1) { p.targetCx = (lw + rw) * 0.5f; p.targetCy = tw + snapHH - 2.0f * dpi; }
                else if (p.dockedEdge == 2) { p.targetCx = (lw + rw) * 0.5f; p.targetCy = bw - snapHH + 2.0f * dpi; }
                else if (p.dockedEdge == 3) { p.targetCx = lw + snapHW - 2.0f * dpi; p.targetCy = (tw + bw) * 0.5f; }
                else if (p.dockedEdge == 4) { p.targetCx = rw - snapHW + 2.0f * dpi; p.targetCy = (tw + bw) * 0.5f; }
                if (p.framesPresented == 0)
                {
                    p.curPillW = p.targetPillW;
                    p.curPillH = p.targetPillH;
                    p.curCx = p.targetCx;
                    p.curCy = p.targetCy;
                    p.velX = p.velY = p.velW = p.velH = 0.0f;
                    p.edgeBlend = 1.0f;
                    p.edgeBlendVel = 0.0f;
                }
                else
                {
                    PushScreenRipple(p, p.targetCx, p.targetCy, 0.95f);
                }
            }
            else
            {
                p.targetCx = (lw + rw) * 0.5f;
                p.targetCy = tw + snapHH + 28.0f * dpi;
            }
            hudDirty = true;
        }

        if (p.dragging)
        {
            POINT pt = {};
            if (GetCursorPos(&pt))
            {
                refreshEdgeMonitor((float)pt.x, (float)pt.y);
                float lw = (float)p.edgeMonRect.left;
                float rw = (float)p.edgeMonRect.right;
                float tw = (float)p.edgeMonRect.top;
                float bw = (float)p.edgeWorkRect.bottom;

                float rawCx = (float)pt.x - p.grabOffX;
                float rawCy = (float)pt.y - p.grabOffY;

                if (edgeDockEnabled)
                {
                    float dTop = (rawCy - halfHCur) - tw;
                    float dBottom = bw - (rawCy + halfHCur);
                    float dLeft = (rawCx - halfWCur) - lw;
                    float dRight = rw - (rawCx + halfWCur);

                    if (p.dockedEdge == 0)
                    {
                        float minDist = dTop;
                        int nearEdge = 1;
                        if (dBottom < minDist) { minDist = dBottom; nearEdge = 2; }
                        if (dLeft < minDist) { minDist = dLeft; nearEdge = 3; }
                        if (dRight < minDist) { minDist = dRight; nearEdge = 4; }
                        if (minDist <= snapPx)
                        {
                            p.dockedEdge = nearEdge;
                            p.visualEdge = nearEdge;
                            p.edgePullRatio = 0.0f;
                            p.dockPullOriginX = (float)pt.x;
                            p.dockPullOriginY = (float)pt.y;
                            if (nearEdge == 3 || nearEdge == 4)
                            {
                                p.targetPillW = vertW;
                                p.targetPillH = vertH;
                                p.grabOffY = ClampF(p.grabOffY, -vertH * 0.35f, vertH * 0.35f);
                                p.vSqX -= 0.75f;
                                p.vSqY += 0.55f;
                            }
                            else
                            {
                                p.targetPillW = horizW;
                                p.targetPillH = horizH;
                                p.grabOffX = ClampF(p.grabOffX, -horizW * 0.35f, horizW * 0.35f);
                                p.vSqY -= 0.75f;
                                p.vSqX += 0.55f;
                            }
                            PushScreenRipple(p, ClampF(rawCx, lw, rw), ClampF(rawCy, tw, bw), 0.85f);
                        }
                    }
                    else
                    {
                        // Ratchet pull-origin deeper toward the docked wall so pushing into or sliding along the edge never triggers jitter!
                        if (p.dockedEdge == 1) p.dockPullOriginY = std::min(p.dockPullOriginY, (float)pt.y);
                        else if (p.dockedEdge == 2) p.dockPullOriginY = std::max(p.dockPullOriginY, (float)pt.y);
                        else if (p.dockedEdge == 3) p.dockPullOriginX = std::min(p.dockPullOriginX, (float)pt.x);
                        else if (p.dockedEdge == 4) p.dockPullOriginX = std::max(p.dockPullOriginX, (float)pt.x);

                        float pull = 0.0f;
                        if (p.dockedEdge == 1) pull = (float)pt.y - p.dockPullOriginY;
                        else if (p.dockedEdge == 2) pull = p.dockPullOriginY - (float)pt.y;
                        else if (p.dockedEdge == 3) pull = (float)pt.x - p.dockPullOriginX;
                        else if (p.dockedEdge == 4) pull = p.dockPullOriginX - (float)pt.x;

                        if (pull >= detachPx)
                        {
                            // Liquid bridge snaps cleanly!
                            int prevEdge = p.dockedEdge;
                            p.dockedEdge = 0;
                            p.edgePullRatio = 0.0f;
                            if (prevEdge == 3 || prevEdge == 4)
                            {
                                p.targetPillW = horizW;
                                p.targetPillH = horizH;
                                p.grabOffX = 0.0f;
                                p.grabOffY = 0.0f;
                                rawCx = (float)pt.x;
                                rawCy = (float)pt.y;
                                p.vSqX += 1.65f;
                            }
                            else
                            {
                                p.vSqY += 1.65f;
                            }
                            PushScreenRipple(p, p.curCx, p.curCy, 1.0f);
                        }
                        else
                        {
                            float posPull = std::max(0.0f, pull);
                            float ratio = ClampF(posPull / std::max(1.0f, detachPx), 0.0f, 1.0f);
                            p.edgePullRatio = ratio;
                            float tether = posPull * (0.38f + 0.28f * ratio);
                            float inset = 2.0f * dpi;
                            float targetHW = p.targetPillW * 0.5f;
                            float targetHH = p.targetPillH * 0.5f;
                            float safeMinX = lw + targetHW + smoothKPx * 0.6f;
                            float safeMaxX = std::max(safeMinX, rw - targetHW - smoothKPx * 0.6f);
                            float safeMinY = tw + targetHH + smoothKPx * 0.6f;
                            float safeMaxY = std::max(safeMinY, bw - targetHH - smoothKPx * 0.6f);
                            if (p.dockedEdge == 1) { rawCx = ClampF(rawCx, safeMinX, safeMaxX); rawCy = tw + targetHH - inset + tether; }
                            else if (p.dockedEdge == 2) { rawCx = ClampF(rawCx, safeMinX, safeMaxX); rawCy = bw - targetHH + inset - tether; }
                            else if (p.dockedEdge == 3) { rawCx = lw + targetHW - inset + tether; rawCy = ClampF(rawCy, safeMinY, safeMaxY); }
                            else if (p.dockedEdge == 4) { rawCx = rw - targetHW + inset - tether; rawCy = ClampF(rawCy, safeMinY, safeMaxY); }
                        }
                    }
                }

                if (p.dockedEdge == 0)
                {
                    p.targetCx = ClampF(rawCx, p.minCx, p.maxCx);
                    p.targetCy = ClampF(rawCy, p.minCy, p.maxCy);
                }
                else
                {
                    p.targetCx = rawCx;
                    p.targetCy = rawCy;
                }
                targetPtrX = (float)pt.x;
                targetPtrY = (float)pt.y;
                targetPtrAlpha = 1.0f;
                dragPtrActive = true;
            }
        }
        else if (edgeDockEnabled && p.dockedEdge != 0)
        {
            // Keep docked pill seamlessly melted into its screen border even when hover-expanding,
            // or tuck into a razor-slim 9 DIP translucent peek lip when LiteMonitor-style edgeAutoHide is active!
            refreshEdgeMonitor(p.curCx, p.curCy);
            float lw = (float)p.edgeMonRect.left;
            float rw = (float)p.edgeMonRect.right;
            float tw = (float)p.edgeMonRect.top;
            float bw = (float)p.edgeWorkRect.bottom;
            bool tucked = edgeAutoHide && !edgeRevealed;
            float inset = 2.0f * dpi;
            float peekPx = 9.0f * dpi;
            float targetHW = p.targetPillW * 0.5f;
            float targetHH = p.targetPillH * 0.5f;
            float safeMinX = lw + targetHW + smoothKPx * 0.6f;
            float safeMaxX = std::max(safeMinX, rw - targetHW - smoothKPx * 0.6f);
            float safeMinY = tw + targetHH + smoothKPx * 0.6f;
            float safeMaxY = std::max(safeMinY, bw - targetHH - smoothKPx * 0.6f);
            p.edgePullRatio = 0.0f;
            if (p.dockedEdge == 1)
            {
                p.targetCx = ClampF(p.targetCx, safeMinX, safeMaxX);
                p.targetCy = tucked ? (tw - targetHH + peekPx) : (tw + targetHH - inset);
            }
            else if (p.dockedEdge == 2)
            {
                p.targetCx = ClampF(p.targetCx, safeMinX, safeMaxX);
                p.targetCy = tucked ? (bw + targetHH - peekPx) : (bw - targetHH + inset);
            }
            else if (p.dockedEdge == 3)
            {
                p.targetCx = tucked ? (lw - targetHW + peekPx) : (lw + targetHW - inset);
                p.targetCy = ClampF(p.targetCy, safeMinY, safeMaxY);
            }
            else if (p.dockedEdge == 4)
            {
                p.targetCx = tucked ? (rw + targetHW - peekPx) : (rw - targetHW + inset);
                p.targetCy = ClampF(p.targetCy, safeMinY, safeMaxY);
            }
        }

        // Compute smooth target for GPU edgeBlend (pre-wets gently when hovering close before snapping!)
        float targetEdgeBlend = 0.0f;
        if (edgeDockEnabled)
        {
            if (p.dockedEdge != 0)
            {
                targetEdgeBlend = 1.0f;
                p.visualEdge = p.dockedEdge;
            }
            else if (p.dragging)
            {
                float lw = (float)p.edgeMonRect.left;
                float rw = (float)p.edgeMonRect.right;
                float tw = (float)p.edgeMonRect.top;
                float bw = (float)p.edgeWorkRect.bottom;
                float dTop = (p.curCy - halfHCur) - tw;
                float dBottom = bw - (p.curCy + halfHCur);
                float dLeft = (p.curCx - halfWCur) - lw;
                float dRight = rw - (p.curCx + halfWCur);
                float minD = dTop; int nearE = 1;
                if (dBottom < minD) { minD = dBottom; nearE = 2; }
                if (dLeft < minD) { minD = dLeft; nearE = 3; }
                if (dRight < minD) { minD = dRight; nearE = 4; }
                float preWetZone = smoothKPx * 1.4f;
                if (minD < preWetZone)
                {
                    targetEdgeBlend = ClampF(1.0f - (minD / std::max(1.0f, preWetZone)), 0.0f, 0.65f);
                    p.visualEdge = nearE;
                }
            }
        }

        const float maxStep = 0.008f;
        float kPos = p.dragging ? 340.0f : 190.0f;
        float cPos = p.dragging ? 28.0f : 20.0f;
        float remaining = std::min(0.033f, std::max(0.001f, dtSeconds));
        while (remaining > 0.0f)
        {
            float step = remaining > maxStep ? maxStep : remaining;
            remaining -= step;

            p.velX += ((p.targetCx - p.curCx) * kPos - p.velX * cPos) * step;
            p.velY += ((p.targetCy - p.curCy) * kPos - p.velY * cPos) * step;
            p.curCx += p.velX * step;
            p.curCy += p.velY * step;

            // 05-liquid-dock edge fusion spring (stiffness=360, damping=26)
            p.edgeBlendVel += ((targetEdgeBlend - p.edgeBlend) * 360.0f - p.edgeBlendVel * 26.0f) * step;
            p.edgeBlend = ClampF(p.edgeBlend + p.edgeBlendVel * step, 0.0f, 1.05f);

            float speedX = std::min(1.0f, std::fabs(p.velX) / (900.0f * dpi));
            float speedY = std::min(1.0f, std::fabs(p.velY) / (900.0f * dpi));
            float targetSqX = 1.0f + speedX * 0.085f - speedY * 0.045f;
            float targetSqY = 1.0f + speedY * 0.085f - speedX * 0.045f;
            p.vSqX += ((targetSqX - p.sqX) * 260.0f - p.vSqX * 19.0f) * step;
            p.vSqY += ((targetSqY - p.sqY) * 260.0f - p.vSqY * 19.0f) * step;
            p.sqX = ClampF(p.sqX + p.vSqX * step, 0.86f, 1.14f);
            p.sqY = ClampF(p.sqY + p.vSqY * step, 0.86f, 1.14f);

            // Always allow width/height spring to run (including live horiz <-> vert morph on side-edge drag!)
            p.velW += ((p.targetPillW - p.curPillW) * 260.0f - p.velW * 25.0f) * step;
            p.velH += ((p.targetPillH - p.curPillH) * 260.0f - p.velH * 25.0f) * step;
            p.curPillW = std::max(44.0f * dpi, p.curPillW + p.velW * step);
            p.curPillH = std::max(28.0f * dpi, p.curPillH + p.velH * step);
        }

        float posEps = 0.08f * dpi;
        float velEps = 0.6f * dpi;
        bool posM = std::fabs(p.curCx - p.targetCx) > posEps || std::fabs(p.curCy - p.targetCy) > posEps
                 || std::fabs(p.velX) > velEps || std::fabs(p.velY) > velEps;
        bool sizeM = std::fabs(p.curPillW - p.targetPillW) > posEps || std::fabs(p.curPillH - p.targetPillH) > posEps
                  || std::fabs(p.velW) > velEps || std::fabs(p.velH) > velEps;
        bool sqM = std::fabs(p.sqX - 1.0f) > 0.0004f || std::fabs(p.sqY - 1.0f) > 0.0004f
                 || std::fabs(p.vSqX) > 0.004f || std::fabs(p.vSqY) > 0.004f;
        bool edgeM = std::fabs(p.edgeBlend - targetEdgeBlend) > 0.002f || std::fabs(p.edgeBlendVel) > 0.01f;

        if (!posM && !p.dragging) { p.curCx = p.targetCx; p.curCy = p.targetCy; p.velX = p.velY = 0.0f; }
        if (!sizeM) { p.curPillW = p.targetPillW; p.curPillH = p.targetPillH; p.velW = p.velH = 0.0f; }
        if (!sqM && !p.dragging) { p.sqX = p.sqY = 1.0f; p.vSqX = p.vSqY = 0.0f; }
        if (!edgeM && !p.dragging)
        {
            p.edgeBlend = targetEdgeBlend;
            p.edgeBlendVel = 0.0f;
            if (p.edgeBlend < 0.002f) p.visualEdge = 0;
        }

        physMoving = p.dragging || posM || sizeM || sqM || edgeM;
        activeSqX = p.sqX;
        activeSqY = p.sqY;

        int pillWInt = std::max(16, (int)std::lround(p.curPillW));
        int pillHInt = std::max(16, (int)std::lround(p.curPillH));
        int pillXInt = (int)std::lround(p.curCx - (float)pillWInt * 0.5f);
        int pillYInt = (int)std::lround(p.curCy - (float)pillHInt * 0.5f);

        reqX = pillXInt - marginL;
        reqY = pillYInt - marginT;
        reqW = pillWInt + marginL + marginR;
        reqH = pillHInt + marginT + marginB;
        if (reqX != p.curX || reqY != p.curY || reqW != p.curW || reqH != p.curH)
            boundsChanged = true;

        float minHalf = std::min(p.curPillW, p.curPillH) * 0.5f;
        float expandFrac = ClampF((minHalf - 29.0f * dpi) / (55.0f * dpi), 0.0f, 1.0f);
        cornerRadiusPx = std::min(minHalf, minHalf + (26.0f * dpi - minHalf) * expandFrac);

        p.shared->outPillCx.store(p.curCx, std::memory_order_relaxed);
        p.shared->outPillCy.store(p.curCy, std::memory_order_relaxed);
        p.shared->outPillW.store(p.curPillW, std::memory_order_relaxed);
        p.shared->outPillH.store(p.curPillH, std::memory_order_relaxed);
        p.shared->outSquashX.store(p.sqX, std::memory_order_relaxed);
        p.shared->outSquashY.store(p.sqY, std::memory_order_relaxed);
        p.shared->outMoving.store(physMoving ? 1 : 0, std::memory_order_relaxed);
        p.shared->outDockedEdge.store(p.dockedEdge, std::memory_order_relaxed);

        if (physMoving) hudDirty = true;
    }

    if (boundsChanged)
    {
        ApplyPanelBoundsOnRenderThread(p, reqX, reqY, reqW, reqH, deviceLost);
        if (deviceLost) return false;
    }
    if (p.curW <= 0 || p.curH <= 0) return false;

    // Resolve screen-space ripples & pointer now that HUD & Dock rects are finalized
    if (spawnHudRip)
    {
        PushScreenRipple(p, (float)(p.curX + marginL) + hudRipX, (float)(p.curY + marginT) + hudRipY, 1.0f);
        hudDirty = true;
    }
    if (spawnDockRip && p.dockEnabled)
    {
        PushScreenRipple(p, dockPillLeftScreen + dockRipX, (float)(p.dockY + p.dockMarginT) + dockRipY, 0.90f);
        dockDirty = true;
    }

    if (!dragPtrActive)
    {
        if (p.dockEnabled && dockPtrIntensity > hudPtrIntensity && dockPtrIntensity > 0.005f)
        {
            targetPtrX = dockPillLeftScreen + dockPtrX;
            targetPtrY = (float)(p.dockY + p.dockMarginT) + dockPtrY;
            targetPtrAlpha = dockPtrIntensity;
        }
        else if (hudPtrIntensity > 0.005f)
        {
            targetPtrX = (float)(p.curX + marginL) + hudPtrX;
            targetPtrY = (float)(p.curY + marginT) + hudPtrY;
            targetPtrAlpha = hudPtrIntensity;
        }
    }

    if (targetPtrAlpha > 0.005f)
    {
        p.ptrScreenX = targetPtrX;
        p.ptrScreenY = targetPtrY;
    }
    float prevPtrAlpha = p.ptrAlpha;
    p.ptrAlpha += (targetPtrAlpha - p.ptrAlpha) * std::min(1.0f, dtSeconds * 10.0f);
    if (std::fabs(targetPtrAlpha - p.ptrAlpha) < 0.002f) p.ptrAlpha = targetPtrAlpha;
    bool ptrAnimating = std::fabs(p.ptrAlpha - targetPtrAlpha) > 0.001f;
    if (std::fabs(p.ptrAlpha - prevPtrAlpha) > 0.0005f)
    {
        float ptrPad = 160.0f * dpi;
        if (hudPtrIntensity > 0.005f || PointNearRect(p.ptrScreenX, p.ptrScreenY, p.curX, p.curY, p.curW, p.curH, ptrPad))
            hudDirty = true;
        if (p.dockEnabled && (dockPtrIntensity > 0.005f || PointNearRect(p.ptrScreenX, p.ptrScreenY, p.dockX, p.dockY, p.dockW, p.dockH, ptrPad)))
            dockDirty = true;
    }

    // Advance Dock closed-form damped spring & trailing smin satellite droplet (1:1 index.html)
    bool dockAnimating = false;
    float dropStretchW = 0.0f;
    if (p.dockEnabled && p.dockHasDrop)
    {
        if (p.dockAnimT < 1.25f)
        {
            float prevDropX = p.dockDropX;
            p.dockAnimT += dtSeconds;
            float sp = EvalDampedSpring(p.dockAnimT);
            p.dockDropX = p.dockFromX + (p.dockTargetX - p.dockFromX) * sp;
            p.dockDropW = p.dockFromW + (p.dockTargetW - p.dockFromW) * sp;
            float dropVel = std::fabs(p.dockDropX - prevDropX) / std::max(0.001f, dtSeconds);
            dropStretchW = std::min(26.0f * dpi, dropVel * 0.028f);
            if (p.dockAnimT >= 1.25f)
            {
                p.dockDropX = p.dockTargetX;
                p.dockDropW = p.dockTargetW;
                dropStretchW = 0.0f;
            }
            else
            {
                dockAnimating = true;
            }
            dockDirty = true;
        }
        if (p.dockSatRad > 0.2f * dpi)
        {
            p.dockSatAge += dtSeconds;
            float pull = 1.0f - std::exp(-dtSeconds * 11.0f);
            p.dockSatX += (p.dockDropX - p.dockSatX) * pull;
            p.dockSatRad = std::max(0.0f, 12.0f * dpi * std::exp(-p.dockSatAge * 4.2f));
            if (p.dockSatRad <= 0.2f * dpi) p.dockSatRad = 0.0f;
            else dockAnimating = true;
            dockDirty = true;
        }
    }

    // Advance water ripples
    bool activeRipples = false;
    for (auto& r : p.ripples)
    {
        if (r.active)
        {
            r.age += dtSeconds;
            if (r.age >= kRippleDuration) r.active = false;
            else activeRipples = true;
        }
    }

    // Panel-wide fade opacity on rootVisual
    float effTargetOpacity = targetOpacity * ClampF(maxOpacity, 0.45f, 1.0f);
    bool opacityChanging = false;
    float opacityDelta = opacityStepPerMs * (dtSeconds * 1000.0f);
    if (p.currentOpacity < effTargetOpacity)
    {
        p.currentOpacity = std::min(effTargetOpacity, p.currentOpacity + opacityDelta);
        opacityChanging = (p.currentOpacity < effTargetOpacity);
    }
    else if (p.currentOpacity > effTargetOpacity)
    {
        p.currentOpacity = std::max(effTargetOpacity, p.currentOpacity - opacityDelta);
        opacityChanging = (p.currentOpacity > effTargetOpacity);
    }

    if (p.rootVisual && std::fabs(p.currentOpacity - p.lastCommittedOpacity) > 0.001f)
    {
        p.rootVisual->SetOpacity(p.currentOpacity);
        p.lastCommittedOpacity = p.currentOpacity;
        dcompNeedsCommit = true;
    }

    if (p.currentOpacity <= 0.001f && effTargetOpacity <= 0.001f)
        return false;

    // HUD pill geometry in screen coordinates
    float hudPillW = (float)std::max(4, p.curW - marginL - marginR);
    float hudPillH = (float)std::max(4, p.curH - marginT - marginB);
    float hudPillHalfW = hudPillW * 0.5f;
    float hudPillHalfH = hudPillH * 0.5f;
    float hudPillCenterScreenX = (float)(p.curX + marginL) + hudPillHalfW;
    float hudPillCenterScreenY = (float)(p.curY + marginT) + hudPillHalfH;

    // Decide separated vs smin-fused state (exact index.html lines 1403-1409 + 4px hysteresis)
    float mergeK = ClampF(mergeRadiusDip, 0.0f, 48.0f) * dpi;
    bool wantMerged = false;
    if (p.dockEnabled)
    {
        float padPx = 29.0f * dpi + mergeK * 0.5f;
        float minSq = std::max(0.75f, std::min(activeSqX, activeSqY));
        float maxSq = std::max(activeSqX, activeSqY);
        float hudPadPx = padPx * (maxSq / minSq);
        float hx = hudPillHalfW * activeSqX + hudPadPx;
        float hy = hudPillHalfH * activeSqY + hudPadPx;
        float dx = dockPillHalfW + padPx;
        float dy = dockPillHalfH + padPx;
        float hyst = p.isMerged ? (4.0f * dpi) : 0.0f;
        wantMerged = (std::fabs(hudPillCenterScreenX - dockPillCenterScreenX) <= (hx + dx + hyst)) &&
                     (std::fabs(hudPillCenterScreenY - dockPillCenterScreenY) <= (hy + dy + hyst));
    }

    bool modeSwitched = (wantMerged != p.isMerged) || dockVisibilityChanged;
    if (modeSwitched)
    {
        hudDirty = true;
        dockDirty = true;
    }

    auto fillCommonCb = [&](CbLayout& cb, const SwapSurface& surf, int vpX, int vpY, int vpW, int vpH, bool hasHud, bool hasDock) {
        std::memset(&cb, 0, sizeof(cb));
        float hdrMode = 0.0f;
        if (surf.cropFormat == DXGI_FORMAT_R16G16B16A16_FLOAT)
            hdrMode = 1.0f;
        else if (g_outputIsHdr && g_sdrWhiteScale > 1.01f)
            hdrMode = 2.0f;

        cb.uRes[0] = (float)vpW;
        cb.uRes[1] = (float)vpH;
        cb.uRes[2] = dpi;
        cb.uRes[3] = mergeK;

        cb.uPillRect[0] = hudPillCenterScreenX - (float)vpX;
        cb.uPillRect[1] = hudPillCenterScreenY - (float)vpY;
        cb.uPillRect[2] = hudPillHalfW;
        cb.uPillRect[3] = hudPillHalfH;

        cb.uCropBounds[0] = surf.validMinU;
        cb.uCropBounds[1] = surf.validMinV;
        cb.uCropBounds[2] = surf.validMaxU;
        cb.uCropBounds[3] = surf.validMaxV;

        cb.uCropScale[0] = (float)vpW / (float)std::max(1, surf.capW);
        cb.uCropScale[1] = (float)vpH / (float)std::max(1, surf.capH);
        cb.uCropScale[2] = 1.0f / (float)std::max(1, surf.capW);
        cb.uCropScale[3] = 1.0f / (float)std::max(1, surf.capH);

        cb.uOverlayScale[0] = 1.0f / (float)std::max(1, p.hudOverlay.capW);
        cb.uOverlayScale[1] = 1.0f / (float)std::max(1, p.hudOverlay.capH);
        cb.uOverlayScale[2] = (float)p.hudOverlay.activeW;
        cb.uOverlayScale[3] = (float)p.hudOverlay.activeH;

        cb.uColorParams[0] = hdrMode;
        cb.uColorParams[1] = g_sdrWhiteScale;
        cb.uColorParams[2] = hasHud ? 1.0f : 0.0f;
        cb.uColorParams[3] = hasDock ? 1.0f : 0.0f;

        cb.uHudMeta[0] = activeSqX;
        cb.uHudMeta[1] = activeSqY;
        cb.uHudMeta[2] = cornerRadiusPx;
        cb.uHudMeta[3] = surf.hasCropContent ? 1.0f : 0.0f;

        cb.uOpt1[0] = refractDip;
        cb.uOpt1[1] = bevelDip;
        cb.uOpt1[2] = chromatic;
        cb.uOpt1[3] = frost;

        cb.uOpt2[0] = specular;
        cb.uOpt2[1] = bodyTint;
        cb.uOpt2[2] = lightness;
        cb.uOpt2[3] = p.dockCornerRadiusPx;

        cb.uPointer[0] = p.ptrScreenX - (float)vpX;
        cb.uPointer[1] = p.ptrScreenY - (float)vpY;
        cb.uPointer[2] = p.ptrAlpha;

        for (int i = 0; i < 4; ++i)
        {
            const auto& r = p.ripples[i];
            cb.uRip[i][0] = r.screenX - (float)vpX;
            cb.uRip[i][1] = r.screenY - (float)vpY;
            cb.uRip[i][2] = r.active ? r.age : 0.0f;
            cb.uRip[i][3] = r.active ? r.amp : 0.0f;
        }

        cb.uDockRect[0] = dockPillCenterScreenX - (float)vpX;
        cb.uDockRect[1] = dockPillCenterScreenY - (float)vpY;
        cb.uDockRect[2] = dockPillHalfW;
        cb.uDockRect[3] = dockPillHalfH;

        float dropRad = std::max(5.0f * dpi, std::min(p.dockDropH * 0.5f, dockPillHalfH - 4.0f * dpi));
        float dropHalfLen = std::max(2.0f * dpi, (p.dockDropW + dropStretchW) * 0.5f - dropRad);
        float dropScreenY = dockPillTopScreen + ((p.dockDropY > 0.5f) ? p.dockDropY : dockPillHalfH);
        cb.uDropA[0] = (dockPillLeftScreen + p.dockDropX) - (float)vpX;
        cb.uDropA[1] = dropScreenY - (float)vpY;
        cb.uDropA[2] = dropHalfLen;
        cb.uDropA[3] = (hasDock && p.dockHasDrop) ? dropRad : 0.0f;

        cb.uDropB[0] = (dockPillLeftScreen + p.dockSatX) - (float)vpX;
        cb.uDropB[1] = dropScreenY - (float)vpY;
        cb.uDropB[2] = 4.0f * dpi;
        cb.uDropB[3] = hasDock ? p.dockSatRad : 0.0f;

        cb.uDockOverlayScale[0] = 1.0f / (float)std::max(1, p.dockOverlay.capW);
        cb.uDockOverlayScale[1] = 1.0f / (float)std::max(1, p.dockOverlay.capH);
        cb.uDockOverlayScale[2] = (float)p.dockOverlay.activeW;
        cb.uDockOverlayScale[3] = (float)p.dockOverlay.activeH;

        cb.uOverlayOrigins[0] = (float)(p.curX - vpX);
        cb.uOverlayOrigins[1] = (float)(p.curY - vpY);
        cb.uOverlayOrigins[2] = (float)(p.dockX - vpX);
        cb.uOverlayOrigins[3] = (float)(p.dockY - vpY);

        // 05-liquid-dock screen-border SDF parameters aligned strictly to the physical monitor border
        float wallL = (float)p.edgeMonRect.left;
        float wallR = (float)p.edgeMonRect.right;
        float wallT = (float)p.edgeMonRect.top;
        float wallB = std::min((float)p.edgeWorkRect.bottom, (float)p.edgeMonRect.bottom);
        cb.uEdgeWall[0] = (wallL + wallR) * 0.5f - (float)vpX;
        cb.uEdgeWall[1] = (wallT + wallB) * 0.5f - (float)vpY;
        cb.uEdgeWall[2] = std::max(1.0f, (wallR - wallL) * 0.5f);
        cb.uEdgeWall[3] = std::max(1.0f, (wallB - wallT) * 0.5f);

        float baseK = ClampF(edgeSmoothKDip, 10.0f, 44.0f) * dpi;
        float stretchedK = baseK * (1.0f + 0.45f * p.edgePullRatio);
        cb.uEdgeParams[0] = (hasHud && edgeDockEnabled && p.visualEdge != 0) ? stretchedK : 0.0f;
        cb.uEdgeParams[1] = p.edgePullRatio;
        cb.uEdgeParams[2] = (hasHud && edgeDockEnabled) ? (float)p.visualEdge : 0.0f;
        cb.uEdgeParams[3] = (hasHud && edgeDockEnabled) ? ClampF(p.edgeBlend, 0.0f, 1.0f) : 0.0f;
    };

    if (wantMerged)
    {
        // ============================================================
        // PASS C: Single unified smin(dHud, dDock, mergeK) Fusion Pass
        // ============================================================
        int extraPad = (int)std::ceil(mergeK * 0.25f);
        int fuseX = std::min(p.curX, p.dockX) - extraPad;
        int fuseY = std::min(p.curY, p.dockY) - extraPad;
        int fuseR = std::max(p.curX + p.curW, p.dockX + p.dockW) + extraPad;
        int fuseB = std::max(p.curY + p.curH, p.dockY + p.dockH) + extraPad;
        int fuseW = std::max(1, fuseR - fuseX);
        int fuseH = std::max(1, fuseB - fuseY);

        int minFuseW = (int)std::ceil(860.0f * dpi);
        int minFuseH = (int)std::ceil(560.0f * dpi);
        if (!EnsureSwapSurface(p.fusionSurf, p.rootVisual.Get(), fuseW, fuseH, minFuseW, minFuseH, 128, 64, &deviceLost))
        {
            if (deviceLost) return false;
            wantMerged = false; // Graceful fallback to separated visuals
        }
        else
        {
            bool fuseDesktopTouched = DoesDesktopUpdateTouchSurface(p.fusionSurf, fuseX, fuseY, fuseW, fuseH, desktopUpdated, nowMs);
            bool fuseRippleTouched = activeRipples && RippleTouchesRect(p, fuseX, fuseY, fuseW, fuseH, dpi);
            bool needFuseDraw = modeSwitched || hudDirty || dockDirty || boundsChanged ||
                                physMoving || dockAnimating || ptrAnimating || opacityChanging ||
                                fuseDesktopTouched || fuseRippleTouched || !p.fusionSurf.hasCropContent;

            if (needFuseDraw)
            {
                UpdateSurfaceCrop(p.fusionSurf, fuseX, fuseY, fuseW, fuseH);

                CbLayout cb;
                fillCommonCb(cb, p.fusionSurf, fuseX, fuseY, fuseW, fuseH, true, true);
                if (!DrawGlassPass(p, p.fusionSurf, p.cbuffer.Get(), cb, fuseX, fuseY, fuseW, fuseH, nowMs, dcompNeedsCommit, deviceLost))
                    return false;

                // Atomic single-Commit visual handoff: fusion ON, hud/dock OFF!
                SetSurfaceOpacity(p.fusionSurf, 1.0f, dcompNeedsCommit);
                SetSurfaceOpacity(p.hudSurf, 0.0f, dcompNeedsCommit);
                SetSurfaceOpacity(p.dockSurf, 0.0f, dcompNeedsCommit);
                p.isMerged = true;

                ProbeLumaRingAsync(p.hudLuma, p.fusionSurf.hasCropContent, p.fusionSurf.cropSrv.Get(),
                                   p.cbuffer.Get(), p.shared->measuredLuma, nowMs);
            }
            return physMoving || dockAnimating || activeRipples || opacityChanging || ptrAnimating;
        }
    }

    // =========================================================================
    // PASS A & B: Separated Independent Visuals (0-draw idle skip per visual!)
    // =========================================================================
    // Expand HUD viewport smoothly toward active screen border so 05-liquid-dock concave
    // glass fillets & stretched liquid neck bridge NEVER clip at the swapchain edge!
    int hudVpX = p.curX;
    int hudVpY = p.curY;
    int hudVpR = p.curX + p.curW;
    int hudVpB = p.curY + p.curH;
    if (edgeDockEnabled && p.visualEdge != 0 && p.edgeBlend > 0.005f)
    {
        int earPad = (int)std::ceil(ClampF(edgeSmoothKDip, 10.0f, 44.0f) * dpi * 1.65f);
        int stageTop = std::max((int)p.edgeMonRect.top, p.stageOriginY);
        int stageLeft = std::max((int)p.edgeMonRect.left, p.stageOriginX);
        int stageRight = (int)p.edgeMonRect.right;
        int stageBottom = std::min((int)p.edgeWorkRect.bottom, (int)p.edgeMonRect.bottom);
        if (p.visualEdge == 1)
        {
            hudVpY = std::min(hudVpY, stageTop);
            hudVpX = std::max(stageLeft, hudVpX - earPad);
            hudVpR = std::min(stageRight, hudVpR + earPad);
        }
        else if (p.visualEdge == 2)
        {
            hudVpB = std::max(hudVpB, stageBottom);
            hudVpX = std::max(stageLeft, hudVpX - earPad);
            hudVpR = std::min(stageRight, hudVpR + earPad);
        }
        else if (p.visualEdge == 3)
        {
            hudVpX = std::min(hudVpX, stageLeft);
            hudVpY = std::max(stageTop, hudVpY - earPad);
            hudVpB = std::min(stageBottom, hudVpB + earPad);
        }
        else if (p.visualEdge == 4)
        {
            hudVpR = std::max(hudVpR, stageRight);
            hudVpY = std::max(stageTop, hudVpY - earPad);
            hudVpB = std::min(stageBottom, hudVpB + earPad);
        }
    }
    int hudVpW = std::max(1, hudVpR - hudVpX);
    int hudVpH = std::max(1, hudVpB - hudVpY);
    if (hudVpW > p.hudSurf.capW || hudVpH > p.hudSurf.capH)
    {
        if (EnsureSwapSurface(p.hudSurf, p.rootVisual.Get(), hudVpW, hudVpH, std::max(p.hudSurf.capW, hudVpW), std::max(p.hudSurf.capH, hudVpH), 64, 32, &deviceLost))
        {
            dcompNeedsCommit = true;
            hudDirty = true;
        }
        else if (deviceLost)
        {
            return false;
        }
    }

    bool hudDesktopTouched = DoesDesktopUpdateTouchSurface(p.hudSurf, hudVpX, hudVpY, hudVpW, hudVpH, desktopUpdated, nowMs);
    bool hudRippleTouched = activeRipples && RippleTouchesRect(p, hudVpX, hudVpY, hudVpW, hudVpH, dpi);
    bool needHudDraw = modeSwitched || hudDirty || boundsChanged || physMoving ||
                       hudDesktopTouched || hudRippleTouched || opacityChanging || !p.hudSurf.hasCropContent;

    if (needHudDraw)
    {
        if (hudDesktopTouched || boundsChanged || modeSwitched || physMoving || !p.hudSurf.hasCropContent)
            UpdateSurfaceCrop(p.hudSurf, hudVpX, hudVpY, hudVpW, hudVpH);

        CbLayout cb;
        fillCommonCb(cb, p.hudSurf, hudVpX, hudVpY, hudVpW, hudVpH, true, false);
        if (!DrawGlassPass(p, p.hudSurf, p.cbuffer.Get(), cb, hudVpX, hudVpY, hudVpW, hudVpH, nowMs, dcompNeedsCommit, deviceLost))
            return false;

        ProbeLumaRingAsync(p.hudLuma, p.hudSurf.hasCropContent, p.hudSurf.cropSrv.Get(),
                           p.cbuffer.Get(), p.shared->measuredLuma, nowMs);
    }

    if (p.dockEnabled)
    {
        int minDockW = (int)std::ceil(420.0f * dpi);
        int minDockH = (int)std::ceil(440.0f * dpi);
        if (EnsureSwapSurface(p.dockSurf, p.rootVisual.Get(), p.dockW, p.dockH, minDockW, minDockH, 64, 32, &deviceLost))
        {
            CreateLumaRing(p.dockLuma);
            bool dockDesktopTouched = DoesDesktopUpdateTouchSurface(p.dockSurf, p.dockX, p.dockY, p.dockW, p.dockH, desktopUpdated, nowMs);
            bool dockRippleTouched = activeRipples && RippleTouchesRect(p, p.dockX, p.dockY, p.dockW, p.dockH, dpi);
            bool needDockDraw = modeSwitched || dockDirty || dockAnimating ||
                                dockDesktopTouched || dockRippleTouched || opacityChanging || !p.dockSurf.hasCropContent;

            if (needDockDraw)
            {
                if (dockDesktopTouched || modeSwitched || !p.dockSurf.hasCropContent)
                    UpdateSurfaceCrop(p.dockSurf, p.dockX, p.dockY, p.dockW, p.dockH);

                CbLayout dockCb;
                fillCommonCb(dockCb, p.dockSurf, p.dockX, p.dockY, p.dockW, p.dockH, false, true);
                // PS_Luma reads uPillRect; point it at uDockRect in Dock-only pass (PS ignores uPillRect when hasHud=0)
                std::memcpy(dockCb.uPillRect, dockCb.uDockRect, sizeof(dockCb.uPillRect));

                if (!DrawGlassPass(p, p.dockSurf, p.dockCbuffer.Get(), dockCb, p.dockX, p.dockY, p.dockW, p.dockH, nowMs, dcompNeedsCommit, deviceLost))
                    return false;

                ProbeLumaRingAsync(p.dockLuma, p.dockSurf.hasCropContent, p.dockSurf.cropSrv.Get(),
                                   p.dockCbuffer.Get(), p.shared->measuredDockLuma, nowMs);
            }
        }
    }

    // Enforce separated-state opacities (zero-cost no-op when unchanged; guarantees recovery & atomic un-merge!)
    SetSurfaceOpacity(p.hudSurf, 1.0f, dcompNeedsCommit);
    SetSurfaceOpacity(p.dockSurf, p.dockEnabled ? 1.0f : 0.0f, dcompNeedsCommit);
    SetSurfaceOpacity(p.fusionSurf, 0.0f, dcompNeedsCommit);
    p.isMerged = false;

    return physMoving || dockAnimating || activeRipples || opacityChanging || ptrAnimating;
}

LRESULT CALLBACK BackdropWndProc(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    switch (msg)
    {
    case WM_ERASEBKGND:
        return 1;
    case WM_NCHITTEST:
        return HTTRANSPARENT;
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    default:
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}

int CreatePanelOnRenderThread(const CreatePanelReq& req)
{
    int adapterIdx = -1, outputIdx = 0;
    FindOutputForPoint(req.x + req.width / 2, req.y + req.height / 2, adapterIdx, outputIdx);

    if (!EnsureDeviceCreated(adapterIdx))
        return 0;

    int w = std::max(1, req.width);
    int h = std::max(1, req.height);
    float dpiScale = req.dpiScale > 0.25f ? req.dpiScale : 1.0f;

    HWND hwnd = req.stageHwnd;
    bool external = (hwnd != nullptr && IsWindow(hwnd));

    if (!external)
    {
        hwnd = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            kBackdropClassName, L"", WS_POPUP,
            req.x, req.y, w, h,
            nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!hwnd)
        {
            g_lastError.store(kErrWindowCreate);
            return 0;
        }
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
        {
            DestroyWindow(hwnd);
            g_lastError.store(kErrCaptureExclude);
            return 0;
        }
    }

    if (!EnsureDuplication(outputIdx))
    {
        if (!external) DestroyWindow(hwnd);
        return 0;
    }

    int id = g_nextId.fetch_add(1);
    auto shared = std::make_shared<PanelSharedState>();
    shared->stageOriginX = req.stageOriginX;
    shared->stageOriginY = req.stageOriginY;
    shared->x = req.x;
    shared->y = req.y;
    shared->width = w;
    shared->height = h;
    shared->dpiScale = dpiScale;
    shared->cornerRadiusPx = req.cornerRadiusPx;
    shared->dirty = true;
    shared->dockDirty = true;
    shared->boundsDirty = false;
    shared->outPillCx.store((float)req.x + (float)w * 0.5f, std::memory_order_relaxed);
    shared->outPillCy.store((float)req.y + (float)h * 0.5f, std::memory_order_relaxed);
    shared->outPillW.store((float)w, std::memory_order_relaxed);
    shared->outPillH.store((float)h, std::memory_order_relaxed);
    shared->diagAdapter.store(g_deviceAdapterIndex, std::memory_order_relaxed);
    shared->diagOutput.store(outputIdx, std::memory_order_relaxed);

    auto p = std::make_unique<RenderPanelObj>();
    p->id = id;
    p->hwnd = hwnd;
    p->ownerHwnd = req.ownerHwnd;
    p->contentHwnd = req.contentHwnd;
    p->externalHwnd = external;
    p->stageMode = external && req.stageMode;
    p->stageOriginX = req.stageOriginX;
    p->stageOriginY = req.stageOriginY;
    p->shared = shared;
    p->curX = req.x;
    p->curY = req.y;
    p->curW = w;
    p->curH = h;
    p->curCx = p->targetCx = (float)req.x + (float)w * 0.5f;
    p->curCy = p->targetCy = (float)req.y + (float)h * 0.5f;
    p->curPillW = p->targetPillW = (float)w;
    p->curPillH = p->targetPillH = (float)h;
    p->adapterIndex = g_deviceAdapterIndex;
    p->outputIndex = outputIdx;
    {
        POINT initPt = { req.x + w / 2, req.y + h / 2 };
        HMONITOR hm = MonitorFromPoint(initPt, MONITOR_DEFAULTTONEAREST);
        MONITORINFO mi = {};
        mi.cbSize = sizeof(mi);
        if (hm && GetMonitorInfoW(hm, &mi))
        {
            p->edgeMonRect = mi.rcMonitor;
            p->edgeWorkRect = mi.rcWork;
        }
    }

    if (!CreatePanelGpuResources(*p, w, h, dpiScale))
    {
        if (!external) DestroyWindow(hwnd);
        g_lastError.store(kErrGpuResources);
        return 0;
    }

    if (FAILED(g_dcompDevice->CreateTargetForHwnd(hwnd, TRUE, &p->target)) ||
        FAILED(p->target->SetRoot(p->rootVisual.Get())) ||
        FAILED(g_dcompDevice->Commit()))
    {
        if (!external) DestroyWindow(hwnd);
        g_lastError.store(kErrDCompTarget);
        return 0;
    }

    if (!external)
    {
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        ReassertPanelZOrder(*p);
    }

    g_renderPanels.emplace(id, std::move(p));
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_sharedPanels.emplace(id, std::move(shared));
    }

    if (g_wakeEvent) SetEvent(g_wakeEvent);
    return id;
}

void ReleasePanelGpuResources(RenderPanelObj& p)
{
    if (p.target) p.target->SetRoot(nullptr);
    p.target.Reset();
    p.rootVisual.Reset();
    p.hudSurf.Reset();
    p.dockSurf.Reset();
    p.fusionSurf.Reset();
    p.hudOverlay.ResetGpuOnly();
    p.dockOverlay.ResetGpuOnly();
    p.hudLuma.Reset();
    p.dockLuma.Reset();
    p.cbuffer.Reset();
    p.dockCbuffer.Reset();
    p.isMerged = false;
    p.lastCommittedOpacity = -1.0f;
}

// Self-healing GPU recovery for long-lived background daemon operation (TDR, sleep/wake, driver update).
void RecoverLostDeviceOnRenderThread()
{
    g_duplication.Reset();
    g_duplicationOutputIndex = -1;
    g_desktopTex.Reset();
    g_desktopW = g_desktopH = 0;
    g_desktopFormat = DXGI_FORMAT_UNKNOWN;
    g_hasDesktopFrame = false;

    for (auto& kv : g_renderPanels) ReleasePanelGpuResources(*kv.second);
    if (g_dcompDevice) g_dcompDevice->Commit();

    g_sampler.Reset();
    g_psLuma.Reset();
    g_ps.Reset();
    g_vs.Reset();
    g_dcompDevice.Reset();
    g_context.Reset();
    g_device.Reset();
    g_dxgiFactory.Reset();
    g_deviceAdapterIndex = -1;

    Sleep(150);

    int adapterIdx = -1, outputIdx = 0;
    if (!g_renderPanels.empty())
    {
        const auto& first = *g_renderPanels.begin()->second;
        FindOutputForPoint(first.curX + first.curW / 2, first.curY + first.curH / 2, adapterIdx, outputIdx);
    }
    if (!EnsureDeviceCreated(adapterIdx)) return;

    g_lastDuplRetryMs = -1000.0;
    EnsureDuplication(outputIdx);

    for (auto& kv : g_renderPanels)
    {
        RenderPanelObj& p = *kv.second;
        p.adapterIndex = g_deviceAdapterIndex;
        p.outputIndex = outputIdx;
        if (p.shared)
        {
            p.shared->diagAdapter.store(g_deviceAdapterIndex, std::memory_order_relaxed);
            p.shared->diagOutput.store(outputIdx, std::memory_order_relaxed);
        }
        if (!p.hwnd || !IsWindow(p.hwnd)) continue;
        float dpi = 1.0f;
        if (p.shared)
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            if (p.shared->dpiScale > 0.25f) dpi = p.shared->dpiScale;
        }
        if (!CreatePanelGpuResources(p, std::max(1, p.curW), std::max(1, p.curH), dpi))
            continue;
        if (p.hudOverlay.activeW > 0 && p.hudOverlay.activeH > 0 && !p.hudOverlay.uploadScratch.empty())
            UploadOverlaySlotToGpu(p.hudOverlay, p.hudOverlay.uploadScratch, p.hudOverlay.activeW, p.hudOverlay.activeH);
        if (p.dockOverlay.activeW > 0 && p.dockOverlay.activeH > 0 && !p.dockOverlay.uploadScratch.empty())
            UploadOverlaySlotToGpu(p.dockOverlay, p.dockOverlay.uploadScratch, p.dockOverlay.activeW, p.dockOverlay.activeH);
        if (SUCCEEDED(g_dcompDevice->CreateTargetForHwnd(p.hwnd, TRUE, &p.target)) &&
            SUCCEEDED(p.target->SetRoot(p.rootVisual.Get())))
        {
            p.rootVisual->SetOpacity(p.currentOpacity);
            p.lastCommittedOpacity = p.currentOpacity;
            if (p.shared)
            {
                std::lock_guard<std::mutex> lock(g_mutex);
                p.shared->dirty = true;
                p.shared->dockDirty = true;
            }
        }
    }
    if (g_dcompDevice) g_dcompDevice->Commit();
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

void DestroyPanelOnRenderThread(int panelId)
{
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_sharedPanels.erase(panelId);
    }

    auto it = g_renderPanels.find(panelId);
    if (it == g_renderPanels.end()) return;
    std::unique_ptr<RenderPanelObj> removed = std::move(it->second);
    g_renderPanels.erase(it);

    ReleasePanelGpuResources(*removed);
    if (g_dcompDevice) g_dcompDevice->Commit();
    if (!removed->externalHwnd && removed->hwnd) DestroyWindow(removed->hwnd);
}

LRESULT CALLBACK WorkerWndProc(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    switch (msg)
    {
    case WM_KLG_IS_SUPPORTED:
    {
        int adapterIdx = -1, outputIdx = 0;
        FindOutputForPoint(0, 0, adapterIdx, outputIdx);
        return EnsureDeviceCreated(adapterIdx) ? 1 : 0;
    }
    case WM_KLG_CREATE_PANEL:
    {
        auto* req = reinterpret_cast<CreatePanelReq*>(lParam);
        req->outPanelId = CreatePanelOnRenderThread(*req);
        return req->outPanelId;
    }
    case WM_KLG_DESTROY_PANEL:
    {
        DestroyPanelOnRenderThread((int)wParam);
        return 0;
    }
    case WM_KLG_REASSERT:
    {
        if (g_duplication)
        {
            QueryOutputColorInfo(g_duplicationDesc.DeviceName, g_outputIsHdr, g_sdrWhiteScale);
            g_lastColorCheckMs = NowMs();
        }
        auto it = g_renderPanels.find((int)wParam);
        if (it != g_renderPanels.end())
        {
            ReassertPanelZOrder(*it->second);
            if (it->second->shared)
            {
                std::lock_guard<std::mutex> lock(g_mutex);
                it->second->shared->dirty = true;
                it->second->shared->dockDirty = true;
            }
        }
        if (g_wakeEvent) SetEvent(g_wakeEvent);
        return 0;
    }
    default:
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}

void WorkerThreadMain()
{
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    g_workerThreadId = GetCurrentThreadId();

    HINSTANCE hInst = GetModuleHandleW(nullptr);

    WNDCLASSEXW bgClass = {};
    bgClass.cbSize = sizeof(bgClass);
    bgClass.lpfnWndProc = BackdropWndProc;
    bgClass.hInstance = hInst;
    bgClass.lpszClassName = kBackdropClassName;
    bgClass.hbrBackground = nullptr;
    RegisterClassExW(&bgClass);

    WNDCLASSW wc = {};
    wc.lpfnWndProc = WorkerWndProc;
    wc.hInstance = hInst;
    wc.lpszClassName = kWorkerClassName;
    RegisterClassW(&wc);

    g_messageWnd = CreateWindowExW(0, wc.lpszClassName, L"", 0, 0, 0, 0, 0,
        HWND_MESSAGE, nullptr, hInst, nullptr);
    SetEvent(g_workerReadyEvent);

    double lastTickMs = NowMs();
    double lastDesktopPollMs = -1000.0;
    bool keepAnimating = false;

    auto anyPanelVisibleOrFading = []() -> bool {
        if (g_renderPanels.empty()) return false;
        std::lock_guard<std::mutex> lock(g_mutex);
        for (const auto& kv : g_renderPanels)
        {
            const RenderPanelObj& p = *kv.second;
            if (p.currentOpacity > 0.001f) return true;
            if (p.shared && p.shared->targetOpacity > 0.001f) return true;
        }
        return false;
    };

    for (;;)
    {
        bool anyActive = anyPanelVisibleOrFading();
        if (!anyActive && g_duplication)
        {
            // Release DXGI Desktop Duplication while all panels are hidden (zero DWM/GPU overhead).
            g_duplication.Reset();
            g_duplicationOutputIndex = -1;
            g_hasDesktopFrame = false;
            keepAnimating = false;
        }

        if (anyActive && keepAnimating && g_pDCompWaitClock)
        {
            g_pDCompWaitClock(1, &g_ctrlEvent, 25);
        }
        else
        {
            DWORD waitMs = INFINITE;
            if (anyActive)
            {
                if (!g_duplication)
                {
                    // Match EnsureDuplication's 350ms backoff (prevents 250Hz spin during fullscreen/UAC).
                    waitMs = 350;
                }
                else if (!g_hasDesktopFrame)
                {
                    waitMs = 8;
                }
                else if (keepAnimating)
                {
                    waitMs = 6;
                }
                else
                {
                    double untilPoll = 15.5 - (NowMs() - lastDesktopPollMs);
                    waitMs = (DWORD)std::max(1, std::min(16, (int)std::ceil(untilPoll)));
                }
            }
            HANDLE waitHandles[2] = { g_wakeEvent, g_ctrlEvent };
            MsgWaitForMultipleObjectsEx(2, waitHandles, waitMs, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        }

        MSG msg;
        bool shouldExit = g_shutdownRequested.load(std::memory_order_acquire);
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE))
        {
            if (msg.message == WM_QUIT)
            {
                shouldExit = true;
                break;
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        if (shouldExit || g_shutdownRequested.load(std::memory_order_acquire))
        {
            g_duplication.Reset();
            g_duplicationOutputIndex = -1;
            g_desktopTex.Reset();
            g_hasDesktopFrame = false;
            for (auto& kv : g_renderPanels)
            {
                ReleasePanelGpuResources(*kv.second);
                if (!kv.second->externalHwnd && kv.second->hwnd)
                    DestroyWindow(kv.second->hwnd);
            }
            g_renderPanels.clear();
            {
                std::lock_guard<std::mutex> lock(g_mutex);
                g_sharedPanels.clear();
            }
            if (g_dcompDevice) g_dcompDevice->Commit();
            g_sampler.Reset();
            g_psLuma.Reset();
            g_ps.Reset();
            g_vs.Reset();
            g_dcompDevice.Reset();
            g_context.Reset();
            g_device.Reset();
            g_dxgiFactory.Reset();
            g_deviceAdapterIndex = -1;
            if (g_messageWnd)
            {
                DestroyWindow(g_messageWnd);
                g_messageWnd = nullptr;
            }
            CoUninitialize();
            return;
        }

        if (!anyPanelVisibleOrFading())
        {
            keepAnimating = false;
            continue;
        }

        bool deviceLost = false;
        int desiredOutput = g_renderPanels.begin()->second->outputIndex;
        if (!g_duplication) EnsureDuplication(desiredOutput, &deviceLost);
        if (deviceLost)
        {
            RecoverLostDeviceOnRenderThread();
            keepAnimating = false;
            continue;
        }

        double nowMs = NowMs();

        if (g_duplication && (nowMs - g_lastColorCheckMs) > 2500.0)
        {
            bool prevHdr = g_outputIsHdr;
            float prevScale = g_sdrWhiteScale;
            QueryOutputColorInfo(g_duplicationDesc.DeviceName, g_outputIsHdr, g_sdrWhiteScale);
            g_lastColorCheckMs = nowMs;
            if (prevHdr != g_outputIsHdr || std::fabs(prevScale - g_sdrWhiteScale) > 0.01f)
            {
                std::lock_guard<std::mutex> lock(g_mutex);
                for (auto& kv : g_sharedPanels)
                {
                    kv.second->dirty = true;
                    kv.second->dockDirty = true;
                }
            }
        }

        bool desktopUpdated = false;
        if (g_duplication && (!g_hasDesktopFrame || (nowMs - lastDesktopPollMs) >= 15.0))
        {
            desktopUpdated = PumpDesktopMirror(g_hasDesktopFrame ? 0 : 12, &deviceLost);
            lastDesktopPollMs = nowMs;
        }
        if (deviceLost)
        {
            RecoverLostDeviceOnRenderThread();
            keepAnimating = false;
            continue;
        }

        float dt = (float)((nowMs - lastTickMs) / 1000.0);
        dt = std::max(0.001f, std::min(dt, 0.05f));
        lastTickMs = nowMs;

        bool dcompCommit = false;
        keepAnimating = false;
        for (auto& kv : g_renderPanels)
        {
            if (RenderOnePanelLockFree(*kv.second, nowMs, dt, desktopUpdated, dcompCommit, deviceLost))
                keepAnimating = true;
            if (deviceLost) break;
        }
        if (deviceLost)
        {
            RecoverLostDeviceOnRenderThread();
            keepAnimating = false;
            continue;
        }
        if (dcompCommit && g_dcompDevice) g_dcompDevice->Commit();
    }
}

void EnsureWorkerRunning()
{
    if (g_shutdownRequested.load(std::memory_order_acquire)) return;
    HANDLE readyEvt = nullptr;
    {
        std::lock_guard<std::mutex> lock(g_workerLifeMutex);
        if (g_shutdownRequested.load(std::memory_order_acquire)) return;
        if (!g_workerStarted)
        {
            g_workerReadyEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            g_wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
            g_ctrlEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
            g_worker = std::thread(WorkerThreadMain);
            g_workerStarted = true;
        }
        readyEvt = g_workerReadyEvent;
    }
    if (readyEvt) WaitForSingleObject(readyEvt, 5000);
}

} // anonymous namespace

// =============================================================== public API

extern "C" KLG_API int Klg_IsSupported(void)
{
    int cached = g_supportedCache.load();
    if (cached >= 0) return cached;
    if (!IsWin10_2004OrGreater())
    {
        g_lastError.store(kErrOsTooOld);
        g_supportedCache.store(0);
        return 0;
    }
    EnsureWorkerRunning();
    if (!g_messageWnd) return 0;
    if (g_ctrlEvent) SetEvent(g_ctrlEvent);
    LRESULT ok = SendMessageW(g_messageWnd, WM_KLG_IS_SUPPORTED, 0, 0);
    g_supportedCache.store(ok ? 1 : 0);
    return ok ? 1 : 0;
}

extern "C" KLG_API int Klg_GetLastError(void)
{
    return g_lastError.load();
}

extern "C" KLG_API int Klg_CreatePanelForStage(
    void* stageHwnd, void* ownerHwnd, void* contentHwnd,
    int stageOriginX, int stageOriginY,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx)
{
    if (!Klg_IsSupported()) return 0;
    EnsureWorkerRunning();
    if (!g_messageWnd) return 0;

    CreatePanelReq req = {};
    req.stageHwnd = (HWND)stageHwnd;
    req.ownerHwnd = (HWND)ownerHwnd;
    req.contentHwnd = (HWND)contentHwnd;
    req.stageMode = (stageHwnd != nullptr);
    req.stageOriginX = stageOriginX;
    req.stageOriginY = stageOriginY;
    req.x = x; req.y = y; req.width = width; req.height = height;
    req.dpiScale = dpiScale;
    req.cornerRadiusPx = cornerRadiusPx;
    req.outPanelId = 0;

    if (g_ctrlEvent) SetEvent(g_ctrlEvent);
    SendMessageW(g_messageWnd, WM_KLG_CREATE_PANEL, 0, reinterpret_cast<LPARAM>(&req));
    return req.outPanelId;
}

extern "C" KLG_API int Klg_CreatePanelForHwnd(
    void* backdropHwnd, void* ownerHwnd, void* contentHwnd,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx)
{
    if (!Klg_IsSupported()) return 0;
    EnsureWorkerRunning();
    if (!g_messageWnd) return 0;

    CreatePanelReq req = {};
    req.stageHwnd = (HWND)backdropHwnd;
    req.ownerHwnd = (HWND)ownerHwnd;
    req.contentHwnd = (HWND)contentHwnd;
    req.stageMode = false;
    req.stageOriginX = x;
    req.stageOriginY = y;
    req.x = x; req.y = y; req.width = width; req.height = height;
    req.dpiScale = dpiScale;
    req.cornerRadiusPx = cornerRadiusPx;
    req.outPanelId = 0;

    if (g_ctrlEvent) SetEvent(g_ctrlEvent);
    SendMessageW(g_messageWnd, WM_KLG_CREATE_PANEL, 0, reinterpret_cast<LPARAM>(&req));
    return req.outPanelId;
}

extern "C" KLG_API int Klg_CreatePanel(
    void* ownerHwnd, void* contentHwnd,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx)
{
    return Klg_CreatePanelForHwnd(nullptr, ownerHwnd, contentHwnd, x, y, width, height, dpiScale, cornerRadiusPx);
}

extern "C" KLG_API void Klg_DestroyPanel(int panelId)
{
    if (panelId == 0 || !g_messageWnd || g_shutdownRequested.load(std::memory_order_acquire)) return;
    if (g_ctrlEvent) SetEvent(g_ctrlEvent);
    SendMessageW(g_messageWnd, WM_KLG_DESTROY_PANEL, (WPARAM)panelId, 0);
}

extern "C" KLG_API void Klg_Shutdown(void)
{
    g_shutdownRequested.store(true, std::memory_order_release);
    std::thread workerToJoin;
    HANDLE hReady = nullptr, hWake = nullptr, hCtrl = nullptr;
    DWORD tid = 0;
    {
        std::lock_guard<std::mutex> lock(g_workerLifeMutex);
        if (!g_workerStarted) return;
        tid = g_workerThreadId;
        hReady = g_workerReadyEvent;
        hWake = g_wakeEvent;
        hCtrl = g_ctrlEvent;
        workerToJoin = std::move(g_worker);
        g_workerStarted = false;
    }
    if (tid != 0) PostThreadMessageW(tid, WM_QUIT, 0, 0);
    if (hCtrl) SetEvent(hCtrl);
    if (hWake) SetEvent(hWake);
    if (workerToJoin.joinable() && GetCurrentThreadId() != tid)
    {
        workerToJoin.join();
    }
    if (hReady) CloseHandle(hReady);
    if (hWake) CloseHandle(hWake);
    if (hCtrl) CloseHandle(hCtrl);
    g_workerReadyEvent = nullptr;
    g_wakeEvent = nullptr;
    g_ctrlEvent = nullptr;
    g_workerThreadId = 0;
}

extern "C" KLG_API void Klg_SetStageOrigin(int panelId, int stageOriginX, int stageOriginY)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->stageOriginX = stageOriginX;
        it->second->stageOriginY = stageOriginY;
        it->second->dirty = true;
        it->second->dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetBounds(int panelId, int x, int y, int width, int height, float cornerRadiusPx)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        if (st.x != x || st.y != y || st.width != width || st.height != height)
            st.boundsDirty = true;
        st.x = x; st.y = y; st.width = width; st.height = height;
        st.cornerRadiusPx = cornerRadiusPx;
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetPillMargins(int panelId, int leftPx, int topPx, int rightPx, int bottomPx)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.marginL = std::max(0, leftPx);
        st.marginT = std::max(0, topPx);
        st.marginR = std::max(0, rightPx);
        st.marginB = std::max(0, bottomPx);
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_UploadOverlayBitmap(
    int panelId, const void* bgraPremulPixels, int width, int height, int strideBytes)
{
    if (panelId == 0 || !bgraPremulPixels || width <= 0 || height <= 0 || strideBytes < width * 4) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        size_t rowBytes = (size_t)width * 4;
        st.pendingOverlayBgra.resize(rowBytes * (size_t)height);
        const uint8_t* src = reinterpret_cast<const uint8_t*>(bgraPremulPixels);
        for (int y = 0; y < height; ++y)
        {
            std::memcpy(st.pendingOverlayBgra.data() + (size_t)y * rowBytes, src + (size_t)y * (size_t)strideBytes, rowBytes);
        }
        st.pendingOverlayW = width;
        st.pendingOverlayH = height;
        st.overlayDirty = true;
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetSpringTarget(
    int panelId, float targetPillCx, float targetPillCy, float targetPillW, float targetPillH, int snap)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdTargetCx = targetPillCx;
        st.cmdTargetCy = targetPillCy;
        st.cmdTargetW = targetPillW;
        st.cmdTargetH = targetPillH;
        st.springSnap = (snap != 0);
        st.hasSpringCmd = true;
        st.dirty = true;
        if (snap != 0)
        {
            st.outPillCx.store(targetPillCx, std::memory_order_relaxed);
            st.outPillCy.store(targetPillCy, std::memory_order_relaxed);
            st.outPillW.store(targetPillW, std::memory_order_relaxed);
            st.outPillH.store(targetPillH, std::memory_order_relaxed);
            st.outSquashX.store(1.0f, std::memory_order_relaxed);
            st.outSquashY.store(1.0f, std::memory_order_relaxed);
            st.outMoving.store(0, std::memory_order_relaxed);
        }
        else
        {
            st.outMoving.store(1, std::memory_order_relaxed);
        }
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_BeginDrag(
    int panelId, float grabOffX, float grabOffY,
    float minCx, float minCy, float maxCx, float maxCy)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdDragging = true;
        st.cmdGrabOffX = grabOffX;
        st.cmdGrabOffY = grabOffY;
        st.cmdMinCx = minCx; st.cmdMinCy = minCy;
        st.cmdMaxCx = maxCx; st.cmdMaxCy = maxCy;
        st.hasDragCmd = true;
        st.dirty = true;
        st.outMoving.store(1, std::memory_order_relaxed);
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_UpdateDragClamp(
    int panelId, float minCx, float minCy, float maxCx, float maxCy)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdClampMinCx = minCx; st.cmdClampMinCy = minCy;
        st.cmdClampMaxCx = maxCx; st.cmdClampMaxCy = maxCy;
        st.hasClampCmd = true;
    }
}

extern "C" KLG_API void Klg_EndDrag(int panelId)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdDragging = false;
        st.hasDragCmd = true;
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_AddSquashImpulse(int panelId, float dvx, float dvy)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.pendingSqImpX += dvx;
        st.pendingSqImpY += dvy;
        st.dirty = true;
        st.outMoving.store(1, std::memory_order_relaxed);
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API int Klg_GetMotionState(
    int panelId,
    float* outPillCx, float* outPillCy,
    float* outPillW, float* outPillH,
    float* outSquashX, float* outSquashY)
{
    if (panelId == 0) return 0;
    std::shared_ptr<PanelSharedState> st;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it != g_sharedPanels.end()) st = it->second;
    }
    if (!st) return 0;
    if (outPillCx) *outPillCx = st->outPillCx.load(std::memory_order_relaxed);
    if (outPillCy) *outPillCy = st->outPillCy.load(std::memory_order_relaxed);
    if (outPillW) *outPillW = st->outPillW.load(std::memory_order_relaxed);
    if (outPillH) *outPillH = st->outPillH.load(std::memory_order_relaxed);
    if (outSquashX) *outSquashX = st->outSquashX.load(std::memory_order_relaxed);
    if (outSquashY) *outSquashY = st->outSquashY.load(std::memory_order_relaxed);
    return st->outMoving.load(std::memory_order_relaxed);
}

extern "C" KLG_API int Klg_GetDockedEdge(int panelId)
{
    if (panelId == 0) return 0;
    std::shared_ptr<PanelSharedState> st;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it != g_sharedPanels.end()) st = it->second;
    }
    if (!st) return 0;
    return st->outDockedEdge.load(std::memory_order_relaxed);
}

// --- 05-liquid-dock 4-Edge Screen-Border Liquid Glass Fusion exports ---

extern "C" KLG_API void Klg_SetEdgeDockConfig(
    int panelId, int enabled, float smoothKDip, float detachDip, float snapDip)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.edgeDockEnabled = (enabled != 0);
        st.edgeSmoothKDip = ClampF(smoothKDip, 10.0f, 44.0f);
        st.edgeDetachDip = ClampF(detachDip, 20.0f, 96.0f);
        st.edgeSnapDip = ClampF(snapDip, 8.0f, std::max(10.0f, st.edgeDetachDip - 6.0f));
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SnapToEdge(int panelId, int edge)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdSnapEdge = edge;
        st.hasEdgeSnapCmd = true;
        st.dirty = true;
        st.outMoving.store(1, std::memory_order_relaxed);
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

// --- Desktop Liquid Glass Fusion Dock exports ---

extern "C" KLG_API void Klg_SetDockConfig(
    int panelId,
    int enabled,
    int overlayX, int overlayY, int overlayW, int overlayH,
    int marginL, int marginT, int marginR, int marginB,
    float cornerRadiusPx,
    float mergeRadiusDip)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.dockEnabled = (enabled != 0);
        st.dockX = overlayX;
        st.dockY = overlayY;
        st.dockW = std::max(0, overlayW);
        st.dockH = std::max(0, overlayH);
        st.dockMarginL = std::max(0, marginL);
        st.dockMarginT = std::max(0, marginT);
        st.dockMarginR = std::max(0, marginR);
        st.dockMarginB = std::max(0, marginB);
        st.dockCornerRadiusPx = std::max(0.0f, cornerRadiusPx);
        if (mergeRadiusDip >= 0.0f)
            st.mergeRadiusDip = ClampF(mergeRadiusDip, 0.0f, 48.0f);
        st.hasDockConfigCmd = true;
        st.dockDirty = true;
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_UploadDockOverlayBitmap(
    int panelId, const void* bgraPremulPixels, int width, int height, int strideBytes)
{
    if (panelId == 0 || !bgraPremulPixels || width <= 0 || height <= 0 || strideBytes < width * 4) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        size_t rowBytes = (size_t)width * 4;
        st.pendingDockOverlayBgra.resize(rowBytes * (size_t)height);
        const uint8_t* src = reinterpret_cast<const uint8_t*>(bgraPremulPixels);
        for (int y = 0; y < height; ++y)
        {
            std::memcpy(st.pendingDockOverlayBgra.data() + (size_t)y * rowBytes, src + (size_t)y * (size_t)strideBytes, rowBytes);
        }
        st.pendingDockOverlayW = width;
        st.pendingDockOverlayH = height;
        st.dockOverlayDirty = true;
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SelectDockTab(
    int panelId, float localCenterX, float localCenterY, float tabWidthPx, float tabHeightPx, int snap)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.cmdDockLocalCx = localCenterX;
        st.cmdDockLocalCy = localCenterY;
        st.cmdDockTabW = tabWidthPx;
        st.cmdDockTabH = tabHeightPx;
        st.cmdDockSnap = (snap != 0);
        st.hasDockSelectCmd = true;
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetDockPointer(int panelId, float localX, float localY, float intensity)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.dockPtrX = localX;
        st.dockPtrY = localY;
        st.dockPtrIntensity = ClampF(intensity, 0.0f, 1.0f);
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SpawnDockRipple(int panelId, float localX, float localY)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.pendingDockRipX = localX;
        st.pendingDockRipY = localY;
        st.hasPendingDockRip = true;
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API float Klg_GetDockLuminance(int panelId)
{
    if (panelId == 0) return -1.0f;
    std::shared_ptr<PanelSharedState> st;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it != g_sharedPanels.end()) st = it->second;
    }
    return st ? st->measuredDockLuma.load(std::memory_order_relaxed) : -1.0f;
}

extern "C" KLG_API void Klg_SetMergeRadius(int panelId, float mergeRadiusDip)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.mergeRadiusDip = ClampF(mergeRadiusDip, 0.0f, 48.0f);
        st.dirty = true;
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetSquash(int panelId, float squashX, float squashY)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->squashX = squashX;
        it->second->squashY = squashY;
        it->second->dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetOpticalParams(
    int panelId, float refractStrengthDip, float bevelWidthDip,
    float chromatic, float frost, float specular, float bodyTint)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.refractStrengthDip = refractStrengthDip;
        st.bevelWidthDip = bevelWidthDip;
        st.chromatic = chromatic;
        st.frost = frost;
        st.specular = specular;
        st.bodyTint = bodyTint;
        st.dirty = true;
        st.dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetLightness(int panelId, float lightness)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->lightness = ClampF(lightness, 0.0f, 1.0f);
        it->second->dirty = true;
        it->second->dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API float Klg_GetBackdropLuminance(int panelId)
{
    if (panelId == 0) return -1.0f;
    std::shared_ptr<PanelSharedState> st;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it != g_sharedPanels.end()) st = it->second;
    }
    return st ? st->measuredLuma.load(std::memory_order_relaxed) : -1.0f;
}

extern "C" KLG_API void Klg_SetPointer(int panelId, float localX, float localY, float intensity)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.hudPtrX = localX;
        st.hudPtrY = localY;
        st.hudPtrIntensity = ClampF(intensity, 0.0f, 1.0f);
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SpawnRipple(int panelId, float localX, float localY)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.pendingHudRipX = localX;
        st.pendingHudRipY = localY;
        st.hasPendingHudRip = true;
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_Show(int panelId, int fadeMs)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->targetOpacity = 1.0f;
        it->second->opacityStepPerMs = fadeMs <= 0 ? 1.0f : (1.0f / (float)fadeMs);
        it->second->dirty = true;
        it->second->dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_Hide(int panelId, int fadeMs)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->targetOpacity = 0.0f;
        it->second->opacityStepPerMs = fadeMs <= 0 ? 1.0f : (1.0f / (float)fadeMs);
        it->second->dirty = true;
        it->second->dockDirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetMaxOpacity(int panelId, float maxOpacity)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        it->second->maxOpacity = ClampF(maxOpacity, 0.45f, 1.0f);
        it->second->opacityStepPerMs = 1.0f;
        it->second->dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_SetEdgeAutoHide(int panelId, int enabled, int revealed)
{
    if (panelId == 0) return;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it == g_sharedPanels.end()) return;
        PanelSharedState& st = *it->second;
        st.edgeAutoHide = (enabled != 0);
        st.edgeRevealed = (revealed != 0);
        st.dirty = true;
    }
    if (g_wakeEvent) SetEvent(g_wakeEvent);
}

extern "C" KLG_API void Klg_ReassertZOrderAndCapture(int panelId)
{
    if (panelId == 0 || !g_messageWnd) return;
    PostMessageW(g_messageWnd, WM_KLG_REASSERT, (WPARAM)panelId, 0);
}

extern "C" KLG_API void Klg_GetDiagnostics(
    int panelId,
    int* outAdapterIndex,
    int* outOutputIndex,
    int* outFramesCaptured,
    int* outFramesPresented)
{
    int adapter = g_deviceAdapterIndex;
    int output = g_duplicationOutputIndex;
    int presented = 0;
    std::shared_ptr<PanelSharedState> st;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_sharedPanels.find(panelId);
        if (it != g_sharedPanels.end()) st = it->second;
    }
    if (st)
    {
        adapter = st->diagAdapter.load(std::memory_order_relaxed);
        output = st->diagOutput.load(std::memory_order_relaxed);
        presented = st->diagPresented.load(std::memory_order_relaxed);
    }
    if (outAdapterIndex) *outAdapterIndex = adapter;
    if (outOutputIndex) *outOutputIndex = output;
    if (outFramesCaptured) *outFramesCaptured = g_framesCaptured.load(std::memory_order_relaxed);
    if (outFramesPresented) *outFramesPresented = presented;
}

BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID)
{
    return TRUE;
}
