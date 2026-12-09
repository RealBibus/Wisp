using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GoPing.Services;

/// <summary>
/// Window helpers for the native screen share: the containing monitor of a
/// window (for DXGI duplication) and its current bounds. The bounds are
/// re-read every capture frame so a moved/resized window keeps sharing.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class NativeWindow
{
    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RECT rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT rect, int size);

    private const int DwmwaExtendedFrameBounds = 9;

    public static nint GetContainingMonitor(nint hwnd)
        => MonitorFromWindow(hwnd, MonitorDefaultToNearest);

    /// <summary>Current window bounds in virtual-screen pixels, DWM frame
    /// bounds when available (excludes the invisible resize border).</summary>
    public static bool TryGetBounds(nint hwnd, out Rectangle bounds)
    {
        bounds = default;
        if (hwnd == 0) return false;
        RECT r;
        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out r, Marshal.SizeOf<RECT>()) == 0
            && r.Right > r.Left && r.Bottom > r.Top)
        {
            bounds = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            return true;
        }
        if (!GetWindowRect(hwnd, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return false;
        bounds = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return true;
    }
}

/// <summary>
/// Draws the mouse cursor into captured frames. DXGI desktop duplication does
/// NOT composite the cursor into the desktop texture — without this the shared
/// picture has no mouse pointer at all.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CursorOverlay
{
    private const int CursorShowing = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public nint hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hMaskBitmap;
        public nint hColorBitmap;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint hIcon, out ICONINFO info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(nint hdc, int x, int y, nint hIcon,
        int width, int height, uint step, nint brushFlickerFree, uint flags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);

    private const uint DiNormal = 0x3;

    /// <summary>Draws the cursor (if visible) into <paramref name="bmp"/>, which
    /// covers <paramref name="virtualRect"/> in virtual-screen coordinates.</summary>
    public static void Draw(Bitmap bmp, Rectangle virtualRect)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CursorShowing) == 0 || ci.hCursor == 0) return;

        int hotspotX = 0, hotspotY = 0;
        if (GetIconInfo(ci.hCursor, out ICONINFO ii))
        {
            hotspotX = ii.xHotspot;
            hotspotY = ii.yHotspot;
            // The bitmaps in ICONINFO are ours to delete.
            if (ii.hMaskBitmap != 0) DeleteObject(ii.hMaskBitmap);
            if (ii.hColorBitmap != 0) DeleteObject(ii.hColorBitmap);
        }

        try
        {
            using Graphics g = Graphics.FromImage(bmp);
            nint hdc = g.GetHdc();
            try
            {
                DrawIconEx(hdc,
                    ci.ptScreenPos.X - virtualRect.X - hotspotX,
                    ci.ptScreenPos.Y - virtualRect.Y - hotspotY,
                    ci.hCursor, 0, 0, 0, nint.Zero, DiNormal);
            }
            finally { g.ReleaseHdc(hdc); }
        }
        catch
        {
            // Cursor drawing is best-effort; never break the capture loop.
        }
    }
}
