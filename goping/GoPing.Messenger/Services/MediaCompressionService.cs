using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GoPing.Services;

/// <summary>Prepares media files for upload without platform-specific codecs.</summary>
public sealed class MediaCompressionService
{
    /// <summary>
    /// Downsamples and re-encodes images as JPEG. Windows imaging (WIC) also
    /// handles WebP, so screenshots saved in that format can be sent too.
    /// Animated GIFs are kept untouched.
    /// </summary>
    public Task<(byte[] Bytes, string Mime, string Extension)> CompressImageAsync(
        byte[] input, int maxDimension = 1920, int quality = 82)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        if (input.Length == 0) throw new ArgumentException("The image is empty.", nameof(input));

        return Task.Run(() => CompressImage(input, Math.Max(1, maxDimension), Math.Clamp(quality, 1, 100)));
    }

    /// <summary>
    /// Media Foundation re-encoding is not used here because it would require COM
    /// interop setup outside this patch. The server-side maxFileBytes limit applies.
    /// </summary>
    public Task<(byte[] Bytes, string Mime, string Extension)> CompressVideoAsync(
        byte[] input, long maxBytes, IProgress<double>? progress = null)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        string extension = VideoExtension(input);
        return Task.FromResult((input, MimeForExtension(extension), extension));
    }

    /// <summary>Removes directories, control characters and illegal file name characters.</summary>
    public static string SafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "upload.bin";
        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder();
        foreach (char c in name.Trim())
        {
            if (char.IsControl(c) || c == '/' || c == '\\' || Array.IndexOf(invalid, c) >= 0)
                continue;
            builder.Append(c);
        }
        string result = builder.ToString().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(result) ? "upload.bin" : result;
    }

    private static (byte[] Bytes, string Mime, string Extension) CompressImage(
        byte[] input, int maxDimension, int quality)
    {
        if (input.Length >= 3 && input[0] == (byte)'G' && input[1] == (byte)'I' && input[2] == (byte)'F')
            return (input, "image/gif", ".gif");

        using var source = new MemoryStream(input, writable: false);
        BitmapFrame frame = BitmapFrame.Create(
            source, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);

        var group = new TransformGroup();
        AddOrientation(group, ReadOrientation(frame.Metadata as BitmapMetadata));
        double scale = Math.Min(1.0, (double)maxDimension / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1.0) group.Children.Add(new ScaleTransform(scale, scale));

        BitmapSource output = group.Children.Count > 0
            ? new TransformedBitmap(frame, group)
            : frame;

        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(output));
        using var target = new MemoryStream();
        encoder.Save(target);
        return (target.ToArray(), "image/jpeg", ".jpg");
    }

    private static int ReadOrientation(BitmapMetadata? metadata)
    {
        try
        {
            object? value = metadata?.GetQuery("System.Orientation");
            return value is null ? 1 : Convert.ToInt32(value);
        }
        catch
        {
            return 1;
        }
    }

    private static void AddOrientation(TransformGroup group, int orientation)
    {
        switch (orientation)
        {
            case 2:
                group.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 3:
                group.Children.Add(new RotateTransform(180));
                break;
            case 4:
                group.Children.Add(new ScaleTransform(1, -1));
                break;
            case 5:
                group.Children.Add(new RotateTransform(90));
                group.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 6:
                group.Children.Add(new RotateTransform(90));
                break;
            case 7:
                group.Children.Add(new RotateTransform(270));
                group.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 8:
                group.Children.Add(new RotateTransform(270));
                break;
        }
    }

    private static string VideoExtension(byte[] input)
    {
        if (input.Length >= 12 && input[4] == (byte)'f' && input[5] == (byte)'t'
            && input[6] == (byte)'y' && input[7] == (byte)'p') return ".mp4";
        if (input.Length >= 4 && input[0] == 0x1A && input[1] == 0x45
            && input[2] == 0xDF && input[3] == 0xA3) return ".webm";
        if (input.Length >= 12 && input[0] == (byte)'R' && input[1] == (byte)'I'
            && input[2] == (byte)'F' && input[3] == (byte)'F') return ".avi";
        return ".mp4";
    }

    private static string MimeForExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        _ => "video/mp4"
    };
}
