using System.IO;
using GoPing.Models;

namespace GoPing.Services;

/// <summary>Compresses a local media file when possible and uploads it to the active chat.</summary>
public sealed class MediaUploadService
{
    private readonly ApiClient _api;
    private readonly MediaCompressionService _compression = new();

    public MediaUploadService(ApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }

    /// <summary>Uploads a file, enforcing the configured byte limit before sending.
    /// Returns the message created by the server so callers can render it at once.</summary>
    public async Task<ChatMessage> UploadAsync(
        string chatId,
        string filePath,
        string kind,
        long maxFileBytes,
        IProgress<double>? progress)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A file path is required.", nameof(filePath));

        progress?.Report(0);
        string mime = MimeForExtension(Path.GetExtension(filePath));
        string fileName = MediaCompressionService.SafeFileName(Path.GetFileName(filePath));
        long sourceLength = new FileInfo(filePath).Length;
        if (maxFileBytes > 0 && sourceLength > maxFileBytes)
            throw new ApiException("FILE_TOO_LARGE",
                $"The file is larger than the {maxFileBytes} byte server limit.");

        // Images are small enough to decode/compress in memory. Videos up to
        // 500 MB are streamed straight from disk instead.
        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mime, "image/gif", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = await File.ReadAllBytesAsync(filePath);
            try
            {
                var compressed = await _compression.CompressImageAsync(bytes);
                bytes = compressed.Bytes;
                mime = compressed.Mime;
                string renamed = Path.ChangeExtension(fileName, compressed.Extension);
                if (!string.IsNullOrWhiteSpace(renamed)) fileName = renamed;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Formats such as WebP and HEIC are not supported by System.Drawing on Windows.
                // Send the original file and let the server accept or reject it by extension.
                AppLog.Warn("Image compression skipped, uploading original: " + ex.Message);
            }
            if (maxFileBytes > 0 && bytes.LongLength > maxFileBytes)
                throw new ApiException("FILE_TOO_LARGE",
                    $"The file is larger than the {maxFileBytes} byte server limit.");
            using var imageStream = new MemoryStream(bytes, writable: false);
            return await _api.UploadMediaAsync(chatId, imageStream, fileName, mime, kind, progress);
        }

        // Video compression is a no-op; stream the original instead of allocating
        // up to 500 MB in memory. ApiClient wraps the stream with a progress stream.
        // FileShare.ReadWrite lets us read files another app holds open with a
        // write lock (Word/OneDrive keep .docx locked while being edited).
        await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite, 81920, true);
        return await _api.UploadMediaAsync(chatId, fileStream, fileName, mime, kind, progress);
    }

    private static string MimeForExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".avi" => "video/x-msvideo",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };
}
