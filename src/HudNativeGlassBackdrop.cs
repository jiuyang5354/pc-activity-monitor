using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PcActivityMonitor
{
    /// <summary>
    /// Managed wrapper around KoraLiquidGlassNative.dll (DXGI Desktop
    /// Duplication + D3D11 Snell refraction/dispersion shader + DirectComposition
    /// presentation, see native/KoraLiquidGlass/).
    ///
    /// Renders the live GPU-refracted glass background pinned immediately below
    /// Kora's HudLayeredWindow content layer. Degrades cleanly and permanently to
    /// CPU rendering if the native DLL is absent or unsupported on this system.
    /// </summary>
    internal sealed class HudNativeGlassBackdrop : IDisposable
    {
        private int _panelId;
        private bool _available;
        private bool _nativeFaulted;
        private Rectangle _bounds;
        private float _cornerRadius;
        private int _marginL, _marginT, _marginR, _marginB;
        private int _stageOriginX, _stageOriginY;
        private float _lightness = -1f;
        private float _squashX = 1f, _squashY = 1f;
        private float _ptrX = float.NaN, _ptrY = float.NaN, _ptrA = -1f;
        private float _dockPtrX = float.NaN, _dockPtrY = float.NaN, _dockPtrA = -1f;
        private float _mergeRadius = -1f;

        public bool IsAvailable { get { return _available; } }

        public bool TryCreateForStage(
            IntPtr stageHwnd,
            IntPtr ownerHwnd,
            IntPtr contentHwnd,
            Point stageOriginPx,
            Rectangle overlayBoundsPx,
            HudOverlayMargins margins,
            float dpiScale,
            float cornerRadiusPx)
        {
            if (_nativeFaulted || stageHwnd == IntPtr.Zero) return false;
            try
            {
                int sup = NativeMethods.Klg_IsSupported();
                _nativeEngineTouched = true;
                if (sup == 0) { _nativeFaulted = true; return false; }
                _panelId = NativeMethods.Klg_CreatePanelForStage(
                    stageHwnd, ownerHwnd, contentHwnd,
                    stageOriginPx.X, stageOriginPx.Y,
                    overlayBoundsPx.X, overlayBoundsPx.Y, overlayBoundsPx.Width, overlayBoundsPx.Height,
                    dpiScale, cornerRadiusPx);
                _available = _panelId != 0;
                _stageOriginX = stageOriginPx.X;
                _stageOriginY = stageOriginPx.Y;
                _bounds = overlayBoundsPx;
                _cornerRadius = cornerRadiusPx;
                _marginL = _marginT = _marginR = _marginB = -1;
                _lightness = -1f;
                _squashX = _squashY = 1f;
                _ptrX = _ptrY = float.NaN;
                _ptrA = -1f;
                _dockPtrX = _dockPtrY = float.NaN;
                _dockPtrA = -1f;
                _mergeRadius = -1f;
                if (_available) SetPillMargins(margins);
                return _available;
            }
            catch (Exception) { _nativeFaulted = true; return false; }
        }

        public void SetStageOrigin(int stageOriginX, int stageOriginY)
        {
            if (!_available) return;
            if (_stageOriginX == stageOriginX && _stageOriginY == stageOriginY) return;
            _stageOriginX = stageOriginX;
            _stageOriginY = stageOriginY;
            Guard(() => NativeMethods.Klg_SetStageOrigin(_panelId, stageOriginX, stageOriginY));
        }

        public void UploadOverlayBitmap(Bitmap premulBitmap, Size activeSize)
        {
            if (!_available || premulBitmap == null || activeSize.Width <= 0 || activeSize.Height <= 0) return;
            int w = Math.Min(activeSize.Width, premulBitmap.Width);
            int h = Math.Min(activeSize.Height, premulBitmap.Height);
            if (w <= 0 || h <= 0) return;

            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = null;
            try
            {
                data = premulBitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                IntPtr scan0 = data.Scan0;
                int stride = data.Stride;
                Guard(() => NativeMethods.Klg_UploadOverlayBitmap(_panelId, scan0, w, h, stride));
            }
            catch (Exception) { }
            finally
            {
                if (data != null)
                {
                    try { premulBitmap.UnlockBits(data); } catch { }
                }
            }
        }

        public bool TryCreate(
            IntPtr backdropHwnd,
            IntPtr ownerHwnd,
            IntPtr contentHwnd,
            Rectangle overlayBoundsPx,
            HudOverlayMargins margins,
            float dpiScale,
            float cornerRadiusPx)
        {
            if (_nativeFaulted) return false;
            try
            {
                int sup = NativeMethods.Klg_IsSupported();
                _nativeEngineTouched = true;
                if (sup == 0) { _nativeFaulted = true; return false; }
                _panelId = backdropHwnd != IntPtr.Zero
                    ? NativeMethods.Klg_CreatePanelForHwnd(
                        backdropHwnd, ownerHwnd, contentHwnd,
                        overlayBoundsPx.X, overlayBoundsPx.Y, overlayBoundsPx.Width, overlayBoundsPx.Height,
                        dpiScale, cornerRadiusPx)
                    : NativeMethods.Klg_CreatePanel(
                        ownerHwnd, contentHwnd,
                        overlayBoundsPx.X, overlayBoundsPx.Y, overlayBoundsPx.Width, overlayBoundsPx.Height,
                        dpiScale, cornerRadiusPx);
                _available = _panelId != 0;
                _bounds = overlayBoundsPx;
                _cornerRadius = cornerRadiusPx;
                _marginL = _marginT = _marginR = _marginB = -1;
                _lightness = -1f;
                _squashX = _squashY = 1f;
                _ptrX = _ptrY = float.NaN;
                _ptrA = -1f;
                _dockPtrX = _dockPtrY = float.NaN;
                _dockPtrA = -1f;
                _mergeRadius = -1f;
                if (_available) SetPillMargins(margins);
                return _available;
            }
            catch (Exception) { _nativeFaulted = true; return false; }
        }

        public void SetBounds(Rectangle overlayBoundsPx, HudOverlayMargins margins, float cornerRadiusPx)
        {
            if (!_available) return;
            SetPillMargins(margins);
            if (_bounds == overlayBoundsPx && Math.Abs(_cornerRadius - cornerRadiusPx) < 0.05f) return;
            _bounds = overlayBoundsPx;
            _cornerRadius = cornerRadiusPx;
            Guard(() => NativeMethods.Klg_SetBounds(
                _panelId, overlayBoundsPx.X, overlayBoundsPx.Y, overlayBoundsPx.Width, overlayBoundsPx.Height, cornerRadiusPx));
        }

        private void SetPillMargins(HudOverlayMargins margins)
        {
            if (!_available) return;
            if (_marginL == margins.Left && _marginT == margins.Top && _marginR == margins.Right && _marginB == margins.Bottom)
                return;
            _marginL = margins.Left;
            _marginT = margins.Top;
            _marginR = margins.Right;
            _marginB = margins.Bottom;
            Guard(() => NativeMethods.Klg_SetPillMargins(_panelId, _marginL, _marginT, _marginR, _marginB));
        }

        public void SetEdgeDockConfig(bool enabled, float smoothKDip, float detachDip, float snapDip)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SetEdgeDockConfig(_panelId, enabled ? 1 : 0, smoothKDip, detachDip, snapDip));
        }

        public void SnapToEdge(int edge)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SnapToEdge(_panelId, edge));
        }

        public void SetEdgeAutoHide(bool enabled, bool revealed)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SetEdgeAutoHide(_panelId, enabled ? 1 : 0, revealed ? 1 : 0));
        }

        public void SetSquash(float squashX, float squashY)
        {
            if (!_available) return;
            if (Math.Abs(squashX - _squashX) < 0.0002f && Math.Abs(squashY - _squashY) < 0.0002f) return;
            _squashX = squashX;
            _squashY = squashY;
            Guard(() => NativeMethods.Klg_SetSquash(_panelId, squashX, squashY));
        }

        public void SetSpringTarget(float targetPillCx, float targetPillCy, float targetPillW, float targetPillH, bool snap)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SetSpringTarget(_panelId, targetPillCx, targetPillCy, targetPillW, targetPillH, snap ? 1 : 0));
        }

        public void BeginDrag(float grabOffX, float grabOffY, float minCx, float minCy, float maxCx, float maxCy)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_BeginDrag(_panelId, grabOffX, grabOffY, minCx, minCy, maxCx, maxCy));
        }

        public void UpdateDragClamp(float minCx, float minCy, float maxCx, float maxCy)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_UpdateDragClamp(_panelId, minCx, minCy, maxCx, maxCy));
        }

        public void EndDrag()
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_EndDrag(_panelId));
        }

        public void AddSquashImpulse(float dvx, float dvy)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_AddSquashImpulse(_panelId, dvx, dvy));
        }

        public bool TryGetMotionState(
            out float pillCx, out float pillCy,
            out float pillW, out float pillH,
            out float squashX, out float squashY,
            out bool isMoving)
        {
            pillCx = pillCy = pillW = pillH = 0f;
            squashX = squashY = 1f;
            isMoving = false;
            if (!_available) return false;
            try
            {
                int moving = NativeMethods.Klg_GetMotionState(
                    _panelId, out pillCx, out pillCy, out pillW, out pillH, out squashX, out squashY);
                isMoving = moving != 0;
                return pillW > 1f && pillH > 1f;
            }
            catch (DllNotFoundException) { DisableNative(); }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { DisableNative(); }
            catch (SEHException) { DisableNative(); }
            return false;
        }

        public int GetDockedEdge()
        {
            if (!_available) return 0;
            try { return NativeMethods.Klg_GetDockedEdge(_panelId); }
            catch (DllNotFoundException) { DisableNative(); }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { DisableNative(); }
            catch (SEHException) { DisableNative(); }
            return 0;
        }

        public void SetOpticalParams(HudGlassSettings settings)
        {
            if (!_available || settings == null) return;
            Guard(() => NativeMethods.Klg_SetOpticalParams(
                _panelId, settings.RefractStrength, settings.BevelWidth,
                settings.Chromatic, settings.Frost, settings.Specular, settings.BodyTint));
            SetMergeRadius(settings.MergeRadius);
        }

        public void SetMergeRadius(float mergeRadiusDip)
        {
            if (!_available) return;
            float clamped = Math.Max(0f, Math.Min(48f, mergeRadiusDip));
            if (Math.Abs(clamped - _mergeRadius) < 0.05f) return;
            _mergeRadius = clamped;
            Guard(() => NativeMethods.Klg_SetMergeRadius(_panelId, clamped));
        }

        public void SetDockConfig(bool enabled, Rectangle overlayBoundsPx, HudOverlayMargins margins, float cornerRadiusPx, float mergeRadiusDip)
        {
            if (!_available) return;
            _mergeRadius = Math.Max(0f, Math.Min(48f, mergeRadiusDip));
            Guard(() => NativeMethods.Klg_SetDockConfig(
                _panelId, enabled ? 1 : 0,
                overlayBoundsPx.X, overlayBoundsPx.Y, overlayBoundsPx.Width, overlayBoundsPx.Height,
                margins.Left, margins.Top, margins.Right, margins.Bottom,
                cornerRadiusPx,
                _mergeRadius));
        }

        public void UploadDockOverlayBitmap(Bitmap premulBitmap, Size activeSize)
        {
            if (!_available || premulBitmap == null || activeSize.Width <= 0 || activeSize.Height <= 0) return;
            int w = Math.Min(activeSize.Width, premulBitmap.Width);
            int h = Math.Min(activeSize.Height, premulBitmap.Height);
            if (w <= 0 || h <= 0) return;

            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = null;
            try
            {
                data = premulBitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                IntPtr scan0 = data.Scan0;
                int stride = data.Stride;
                Guard(() => NativeMethods.Klg_UploadDockOverlayBitmap(_panelId, scan0, w, h, stride));
            }
            catch (Exception) { }
            finally
            {
                if (data != null)
                {
                    try { premulBitmap.UnlockBits(data); } catch { }
                }
            }
        }

        public void SelectDockTab(float localCenterX, float localCenterY, float tabWidthPx, float tabHeightPx, bool snap)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SelectDockTab(_panelId, localCenterX, localCenterY, tabWidthPx, tabHeightPx, snap ? 1 : 0));
        }

        public void SetDockPointer(float localX, float localY, float intensity)
        {
            if (!_available) return;
            if (!float.IsNaN(_dockPtrX) &&
                Math.Abs(localX - _dockPtrX) < 0.35f &&
                Math.Abs(localY - _dockPtrY) < 0.35f &&
                Math.Abs(intensity - _dockPtrA) < 0.008f)
                return;
            _dockPtrX = localX;
            _dockPtrY = localY;
            _dockPtrA = intensity;
            Guard(() => NativeMethods.Klg_SetDockPointer(_panelId, localX, localY, intensity));
        }

        public void SpawnDockRipple(float localX, float localY)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SpawnDockRipple(_panelId, localX, localY));
        }

        public bool TryGetDockLuminance(out float luminance)
        {
            luminance = -1f;
            if (!_available) return false;
            try
            {
                float v = NativeMethods.Klg_GetDockLuminance(_panelId);
                if (v >= 0f && v <= 1f)
                {
                    luminance = v;
                    return true;
                }
            }
            catch (DllNotFoundException) { DisableNative(); }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { DisableNative(); }
            catch (SEHException) { DisableNative(); }
            return false;
        }

        public void SetLightness(float lightness)
        {
            if (!_available) return;
            float clamped = Math.Max(0f, Math.Min(1f, lightness));
            if (Math.Abs(clamped - _lightness) < 0.008f) return;
            _lightness = clamped;
            Guard(() => NativeMethods.Klg_SetLightness(_panelId, clamped));
        }

        public bool TryGetLuminance(out float luminance)
        {
            luminance = -1f;
            if (!_available) return false;
            try
            {
                float v = NativeMethods.Klg_GetBackdropLuminance(_panelId);
                if (v >= 0f && v <= 1f)
                {
                    luminance = v;
                    return true;
                }
            }
            catch (DllNotFoundException) { DisableNative(); }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { DisableNative(); }
            catch (SEHException) { DisableNative(); }
            return false;
        }

        public void SetPointer(float localX, float localY, float intensity)
        {
            if (!_available) return;
            if (!float.IsNaN(_ptrX) &&
                Math.Abs(localX - _ptrX) < 0.35f &&
                Math.Abs(localY - _ptrY) < 0.35f &&
                Math.Abs(intensity - _ptrA) < 0.008f)
                return;
            _ptrX = localX;
            _ptrY = localY;
            _ptrA = intensity;
            Guard(() => NativeMethods.Klg_SetPointer(_panelId, localX, localY, intensity));
        }

        public void SpawnRipple(float localX, float localY)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SpawnRipple(_panelId, localX, localY));
        }

        public void Show(int fadeMs)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_Show(_panelId, fadeMs));
        }

        public void Hide(int fadeMs)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_Hide(_panelId, fadeMs));
        }

        public void SetMaxOpacity(float maxOpacity)
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_SetMaxOpacity(_panelId, Math.Max(0.45f, Math.Min(1.0f, maxOpacity))));
        }

        public void ReassertZOrderAndCapture()
        {
            if (!_available) return;
            Guard(() => NativeMethods.Klg_ReassertZOrderAndCapture(_panelId));
        }

        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception) { DisableNative(); }
        }

        private void DisableNative()
        {
            _nativeFaulted = true;
            Dispose();
        }

        private static bool _nativeEngineTouched;

        public static void ShutdownEngine()
        {
            if (!_nativeEngineTouched) return;
            _nativeEngineTouched = false;
            try { NativeMethods.Klg_Shutdown(); } catch { /* best effort */ }
        }

        public void Dispose()
        {
            int id = _panelId;
            _panelId = 0;
            _available = false;
            if (id != 0)
            {
                try { NativeMethods.Klg_DestroyPanel(id); } catch { /* best effort */ }
            }
        }

        private static class NativeMethods
        {
            private const string Dll = "KoraLiquidGlassNative.dll";

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int Klg_IsSupported();

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int Klg_CreatePanelForStage(
                IntPtr stageHwnd, IntPtr ownerHwnd, IntPtr contentHwnd,
                int stageOriginX, int stageOriginY,
                int x, int y, int width, int height,
                float dpiScale, float cornerRadiusPx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int Klg_CreatePanelForHwnd(
                IntPtr backdropHwnd, IntPtr ownerHwnd, IntPtr contentHwnd,
                int x, int y, int width, int height,
                float dpiScale, float cornerRadiusPx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int Klg_CreatePanel(
                IntPtr ownerHwnd, IntPtr contentHwnd,
                int x, int y, int width, int height,
                float dpiScale, float cornerRadiusPx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_DestroyPanel(int panelId);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SetStageOrigin(int panelId, int stageOriginX, int stageOriginY);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetBounds(int panelId, int x, int y, int width, int height, float cornerRadiusPx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetPillMargins(int panelId, int leftPx, int topPx, int rightPx, int bottomPx);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_UploadOverlayBitmap(
                int panelId, IntPtr bgraPremulPixels, int width, int height, int strideBytes);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetSpringTarget(
                int panelId, float targetPillCx, float targetPillCy, float targetPillW, float targetPillH, int snap);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_BeginDrag(
                int panelId, float grabOffX, float grabOffY, float minCx, float minCy, float maxCx, float maxCy);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_UpdateDragClamp(
                int panelId, float minCx, float minCy, float maxCx, float maxCy);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_EndDrag(int panelId);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_AddSquashImpulse(int panelId, float dvx, float dvy);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int Klg_GetMotionState(
                int panelId,
                out float outPillCx, out float outPillCy,
                out float outPillW, out float outPillH,
                out float outSquashX, out float outSquashY);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int Klg_GetDockedEdge(int panelId);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetEdgeDockConfig(
                int panelId, int enabled, float smoothKDip, float detachDip, float snapDip);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SnapToEdge(int panelId, int edge);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetEdgeAutoHide(int panelId, int enabled, int revealed);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetDockConfig(
                int panelId, int enabled,
                int overlayX, int overlayY, int overlayW, int overlayH,
                int marginL, int marginT, int marginR, int marginB,
                float cornerRadiusPx,
                float mergeRadiusDip);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_UploadDockOverlayBitmap(
                int panelId, IntPtr bgraPremulPixels, int width, int height, int strideBytes);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SelectDockTab(
                int panelId, float localCenterX, float localCenterY, float tabWidthPx, float tabHeightPx, int snap);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetDockPointer(
                int panelId, float localX, float localY, float intensity);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SpawnDockRipple(int panelId, float localX, float localY);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern float Klg_GetDockLuminance(int panelId);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetMergeRadius(int panelId, float mergeRadiusDip);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SetSquash(int panelId, float squashX, float squashY);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void Klg_SetOpticalParams(
                int panelId, float refractStrengthDip, float bevelWidthDip,
                float chromatic, float frost, float specular, float bodyTint);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SetLightness(int panelId, float lightness);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern float Klg_GetBackdropLuminance(int panelId);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SetPointer(int panelId, float localX, float localY, float intensity);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SpawnRipple(int panelId, float localX, float localY);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_Show(int panelId, int fadeMs);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_Hide(int panelId, int fadeMs);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_SetMaxOpacity(int panelId, float maxOpacity);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_ReassertZOrderAndCapture(int panelId);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Klg_Shutdown();
        }
    }
}
