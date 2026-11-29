using System.IO;
using System.Text;

namespace GoPing.Services;

/// <summary>
/// Cross-platform media preparation. Files are uploaded untouched so every
/// format is supported; only the MIME type/extension is derived from content.
/// </summary>
public sealed class MediaCompressionService
{
    public Task<(byte[] Bytes, string Mime, string Extension)> CompressImageAsync(
        byte[] input, int maxDimension = 1920, int quality = 82)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length == 0) throw new ArgumentException("The image is empty.", nameof(input));

        string mime = ImageMime(input);
        return Task.FromResult((input, mime, ExtensionForMime(mime)));
    }

    public Task<(byte[] Bytes, string Mime, string Extension)> CompressVideoAsync(
        byte[] input, long maxBytes, IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        string extension = VideoExtension(input);
        progress?.Report(100);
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

    private static string ImageMime(byte[] input)
    {
        if (input.Length >= 3 && input[0] == (byte)'G' && input[1] == (byte)'I' && input[2] == (byte)'F')
            return "image/gif";
        if (input.Length >= 8 && input[0] == 0x89 && input[1] == (byte)'P' && input[2] == (byte)'N' && input[3] == (byte)'G')
            return "image/png";
        if (input.Length >= 12 && input[0] == (byte)'R' && input[1] == (byte)'I' && input[2] == (byte)'F' && input[3] == (byte)'F'
            && input[8] == (byte)'W' && input[9] == (byte)'E' && input[10] == (byte)'B' && input[11] == (byte)'P')
            return "image/webp";
        if (input.Length >= 2 && input[0] == 0xFF && input[1] == 0xD8) return "image/jpeg";
        return "application/octet-stream";
    }

    private static string ExtensionForMime(string mime) => mime switch
    {
        "image/gif" => ".gif",
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/jpeg" => ".jpg",
        _ => ".bin"
    };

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
