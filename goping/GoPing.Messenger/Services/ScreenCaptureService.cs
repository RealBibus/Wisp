using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using GoPing.Models;

namespace GoPing.Services;

/// <summary>
/// Captures a monitor or window through GDI on Windows and returns JPEG data URLs.
/// Used both for the screen-picker thumbnails and for live frames that are pushed
/// into the call page's canvas via startScreenShareExternal().
/// </summary>
[SupportedOSPlatform("windows")]
public static class ScreenCaptureService
{
    private const int PW_RENDERFULLCONTENT = 0x00000002;
    private const int CURSOR_SHOWING = 0x00000001;
    private const int DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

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
        public nint hbmMask;
        public nint hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(out CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(nint hdc, int xLeft, int yTop, nint hIcon,
        int cxWidth, int cyHeight, int istepIfAniCur, nint hbrFlickerFreeDraw, int diFlags);

    [DllImport("user32.dll")]
    private static extern bool DeleteObject(nint hObject);

    private static void DrawCursor(Graphics g, int left, int top)
    {
        try
        {
            if (!GetCursorInfo(out CURSORINFO info) || info.flags != CURSOR_SHOWING || info.hCursor == 0) return;
            if (!GetIconInfo(info.hCursor, out ICONINFO icon)) return;
            try
            {
                if (icon.hbmMask != 0) DeleteObject(icon.hbmMask);
                if (icon.hbmColor != 0) DeleteObject(icon.hbmColor);
            }
            catch { }
            nint hdc = g.GetHdc();
            try
            {
                DrawIconEx(hdc, info.ptScreenPos.X - icon.xHotspot - left,
                    info.ptScreenPos.Y - icon.yHotspot - top, info.hCursor,
                    0, 0, 0, nint.Zero, DI_NORMAL);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint hWnd, nint hdcBlt, uint nFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public static byte[]? CaptureJpeg(ScreenShareSource source, int maxWidth = 1600, long quality = 75L)
    {
        try
        {
            int left = source.Left, top = source.Top, width = source.Width, height = source.Height;
            if (width <= 0 || height <= 0) return null;

            // Monitor captures go through DXGI Desktop Duplication (fast, GPU-side,
            // handles fullscreen games); GDI is only the fallback.
            Bitmap? dxgiBitmap = null;
            bool dxgiHealthy = false;
            if (source.Kind == ScreenShareKind.Monitor && OperatingSystem.IsWindows())
            {
                dxgiHealthy = DesktopDuplication.TryCapture(source.Handle,
                    new Rectangle(left, top, width, height), out dxgiBitmap);
                if (dxgiHealthy && dxgiBitmap is null)
                {
                    // No new frame since the last call — reuse the previous JPEG so
                    // the loop keeps a steady pace without re-encoding a static image.
                    byte[]? cached = GetCachedMonitorJpeg(source, maxWidth, quality);
                    if (cached is not null) return cached;
                }
            }

            try
            {
                if (dxgiBitmap is not null)
                {
                    using (Graphics g = Graphics.FromImage(dxgiBitmap))
                    {
                        // Desktop duplication does not composite the pointer either —
                        // draw it explicitly, otherwise viewers see a cursorless screen.
                        DrawCursor(g, left, top);
                    }
                    byte[] encoded = EncodeJpeg(dxgiBitmap, maxWidth, quality);
                    CacheMonitorJpeg(source, maxWidth, quality, encoded);
                    return encoded;
                }
            }
            finally
            {
                dxgiBitmap?.Dispose();
            }
            // DXGI unavailable (HDR, secure desktop…) or failed — GDI path below.

            bool printed = false;
            using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                if (source.Kind == ScreenShareKind.Window && source.Handle != 0)
                {
                    nint hdc = g.GetHdc();
                    try
                    {
                        printed = PrintWindow(source.Handle, hdc, PW_RENDERFULLCONTENT);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }

                if (!printed)
                {
                    g.CopyFromScreen(left, top, 0, 0, new Size(width, height));
                }

                // GDI capture never includes the pointer — draw it explicitly,
                // otherwise viewers see the screen without any cursor.
                DrawCursor(g, left, top);
            }

            return EncodeJpeg(bitmap, maxWidth, quality);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Screen capture failed for {source.Name}: {ex.Message}");
            return null;
        }
    }

    // ---------- static-frame JPEG cache (per monitor + encode settings) ----------

    private static nint? _cacheKey;
    private static int _cacheWidth;
    private static long _cacheQuality;
    private static byte[]? _cacheJpeg;

    private static byte[]? GetCachedMonitorJpeg(ScreenShareSource source, int maxWidth, long quality)
    {
        if (_cacheKey == source.Handle && _cacheWidth == maxWidth && _cacheQuality == quality)
            return _cacheJpeg;
        return null;
    }

    private static void CacheMonitorJpeg(ScreenShareSource source, int maxWidth, long quality, byte[] jpeg)
    {
        _cacheKey = source.Handle;
        _cacheWidth = maxWidth;
        _cacheQuality = quality;
        _cacheJpeg = jpeg;
    }

    public static string? CaptureDataUrl(ScreenShareSource source, int maxWidth = 1600, long quality = 75L)
    {
        byte[]? bytes = CaptureJpeg(source, maxWidth, quality);
        return bytes is null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
    }

    private static byte[] EncodeJpeg(Bitmap bitmap, int maxWidth, long quality)
    {
        Bitmap scaled = bitmap;
        if (bitmap.Width > maxWidth)
        {
            int h = Math.Max(1, (int)Math.Round(bitmap.Height * (double)maxWidth / bitmap.Width));
            scaled = new Bitmap(bitmap, new Size(maxWidth, h));
        }

        try
        {
            using var stream = new MemoryStream();
            ImageCodecInfo? codec = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (codec is not null)
            {
                using var encoderParams = new EncoderParameters(1);
                encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                scaled.Save(stream, codec, encoderParams);
            }
            else
            {
                scaled.Save(stream, ImageFormat.Jpeg);
            }
            return stream.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(scaled, bitmap)) scaled.Dispose();
        }
    }
}
