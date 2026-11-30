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
            }

            return EncodeJpeg(bitmap, maxWidth, quality);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Screen capture failed for {source.Name}: {ex.Message}");
            return null;
        }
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
