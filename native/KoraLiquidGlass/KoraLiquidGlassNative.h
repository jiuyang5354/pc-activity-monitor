// KoraLiquidGlassNative.h
// Native Windows 10 (2004+) / 11 D3D11 + DXGI Output5 + DirectComposition
// real-time liquid-glass & smin fusion engine for Kora Mini HUD + Desktop Dock.
//
// Features:
//  - Zero-VRAM full-desktop DirectComposition stage (Klg_CreatePanelForStage)
//  - Dynamic split / merged 3-visual architecture (HUD + Dock + atomic smin Fusion)
//    preserving 160 Hz zero-stutter performance & 0-draw idle skipping
//  - Hardware compositor-clock VSync locking (DCompositionWaitForCompositorClock)
//  - Native C++ 2nd-order HUD springs + closed-form damped-spring Dock water-drop
//    slider & trailing satellite droplet split/merge (1:1 index.html parity)
//  - Triple-buffered DXGI_SWAP_EFFECT_FLIP_DISCARD (zero Present stall)
//  - Single-pass GPU overlay compositing for BOTH HUD (squashed 1:1) & Dock
//  - DXGI dirty-rect incremental copy + GPU device-lost self-healing
//  - Zero-stall 2-slot async PS_Luma HDR-normalized luminance probes (HUD + Dock)

#pragma once

#include <stdint.h>

#if defined(KLG_BUILD_DLL) || defined(KORALIQUIDGLASSNATIVE_EXPORTS)
#define KLG_API __declspec(dllexport)
#else
#define KLG_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

KLG_API int  Klg_IsSupported(void);
KLG_API int  Klg_GetLastError(void);

KLG_API int  Klg_CreatePanelForStage(
    void* stageHwnd,
    void* ownerHwnd,
    void* contentHwnd,
    int stageOriginX, int stageOriginY,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx);

KLG_API int  Klg_CreatePanelForHwnd(
    void* backdropHwnd,
    void* ownerHwnd,
    void* contentHwnd,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx);

KLG_API int  Klg_CreatePanel(
    void* ownerHwnd,
    void* contentHwnd,
    int x, int y, int width, int height,
    float dpiScale, float cornerRadiusPx);

KLG_API void Klg_DestroyPanel(int panelId);
KLG_API void Klg_SetStageOrigin(int panelId, int stageOriginX, int stageOriginY);

KLG_API void Klg_SetBounds(
    int panelId,
    int x, int y, int width, int height,
    float cornerRadiusPx);

KLG_API void Klg_SetPillMargins(
    int panelId,
    int leftPx, int topPx, int rightPx, int bottomPx);

KLG_API void Klg_UploadOverlayBitmap(
    int panelId,
    const void* bgraPremulPixels,
    int width, int height, int strideBytes);

// --- Native Compositor-Clock HUD Physics (160Hz+ VSync-locked in C++) ---

KLG_API void Klg_SetSpringTarget(
    int panelId,
    float targetPillCx, float targetPillCy,
    float targetPillW, float targetPillH,
    int snap);

KLG_API void Klg_BeginDrag(
    int panelId,
    float grabOffX, float grabOffY,
    float minCx, float minCy, float maxCx, float maxCy);

KLG_API void Klg_UpdateDragClamp(
    int panelId,
    float minCx, float minCy, float maxCx, float maxCy);

KLG_API void Klg_EndDrag(int panelId);
KLG_API void Klg_AddSquashImpulse(int panelId, float dvx, float dvy);

KLG_API int Klg_GetMotionState(
    int panelId,
    float* outPillCx, float* outPillCy,
    float* outPillW, float* outPillH,
    float* outSquashX, float* outSquashY);

// Returns current 05-liquid-dock edge state (0=Free, 1=Top, 2=Bottom, 3=Left, 4=Right).
KLG_API int Klg_GetDockedEdge(int panelId);

// Configures 4-edge liquid border fusion parameters (smoothK, detach threshold, snap threshold in DIP).
KLG_API void Klg_SetEdgeDockConfig(
    int panelId, int enabled, float smoothKDip, float detachDip, float snapDip);

// Snaps the panel to a screen border (0=Free, 1=Top, 2=Bottom, 3=Left, 4=Right).
KLG_API void Klg_SnapToEdge(int panelId, int edge);

// --- Desktop Liquid Glass Fusion Dock (same DComp stage + smin bridge) ---

// Configures or disables the companion secondary Liquid Glass panel (e.g. Liquid Glass Tweaks
// panel) in screen coordinates on the same DComp stage with real smin liquid fusion.
// overlayX/Y/W/H is the panel's inflated overlay rect (card + shadow margins);
// cornerRadiusPx <= 0 uses full pill capsule radius (halfHeight).
KLG_API void Klg_SetDockConfig(
    int panelId,
    int enabled,
    int overlayX, int overlayY, int overlayW, int overlayH,
    int marginL, int marginT, int marginR, int marginB,
    float cornerRadiusPx,
    float mergeRadiusDip);

// Uploads the secondary panel's premultiplied 32bpp BGRA UI overlay bitmap.
KLG_API void Klg_UploadDockOverlayBitmap(
    int panelId,
    const void* bgraPremulPixels,
    int width, int height, int strideBytes);

// Triggers damped-spring active water-drop indicator + trailing satellite droplet
// split/merge inside the secondary glass panel (localCenterX/Y relative to card top-left).
// Pass tabHeightPx <= 0 to hide the active water-drop (e.g. Custom preset).
KLG_API void Klg_SelectDockTab(
    int panelId,
    float localCenterX,
    float localCenterY,
    float tabWidthPx,
    float tabHeightPx,
    int snap);

// Updates pointer hover illumination over the Dock (pill-local coords).
KLG_API void Klg_SetDockPointer(
    int panelId,
    float localX, float localY, float intensity);

// Spawns an optical water ripple on the Dock (propagates across smin neck into HUD!).
KLG_API void Klg_SpawnDockRipple(int panelId, float localX, float localY);

// Lock-free read of Dock's independent HDR-normalized GPU backdrop luminance (0..1, or -1 if unprobed).
KLG_API float Klg_GetDockLuminance(int panelId);

// Sets smin liquid surface-tension merge radius in DIP (0..36, default 16).
KLG_API void Klg_SetMergeRadius(int panelId, float mergeRadiusDip);

KLG_API void Klg_SetSquash(int panelId, float squashX, float squashY);

KLG_API void Klg_SetOpticalParams(
    int panelId,
    float refractStrengthDip,
    float bevelWidthDip,
    float chromatic,
    float frost,
    float specular,
    float bodyTint);

KLG_API void Klg_SetLightness(int panelId, float lightness);
KLG_API float Klg_GetBackdropLuminance(int panelId);
KLG_API void Klg_SetPointer(int panelId, float localX, float localY, float intensity);
KLG_API void Klg_SpawnRipple(int panelId, float localX, float localY);
KLG_API void Klg_Show(int panelId, int fadeMs);
KLG_API void Klg_Hide(int panelId, int fadeMs);
KLG_API void Klg_SetMaxOpacity(int panelId, float maxOpacity);
KLG_API void Klg_SetEdgeAutoHide(int panelId, int enabled, int revealed);
KLG_API void Klg_ReassertZOrderAndCapture(int panelId);

KLG_API void Klg_GetDiagnostics(
    int panelId,
    int* outAdapterIndex,
    int* outOutputIndex,
    int* outFramesCaptured,
    int* outFramesPresented);

// Gracefully stops the background render thread and releases all D3D11/DComp/DXGI resources.
KLG_API void Klg_Shutdown(void);

#ifdef __cplusplus
}
#endif
