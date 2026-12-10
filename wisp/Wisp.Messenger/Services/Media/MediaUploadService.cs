using System.IO;
using Wisp.Models;

namespace Wisp.Services;


public sealed class MediaUploadService
{
    private readonly ApiClient _api;
    private readonly MediaCompressionService _compression = new();

    public MediaUploadService(ApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }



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


                AppLog.Warn("Image compression skipped, uploading original: " + ex.Message);
            }
            if (maxFileBytes > 0 && bytes.LongLength > maxFileBytes)
                throw new ApiException("FILE_TOO_LARGE",
                    $"The file is larger than the {maxFileBytes} byte server limit.");
            using var imageStream = new MemoryStream(bytes, writable: false);
            return await _api.UploadMediaAsync(chatId, imageStream, fileName, mime, kind, progress);
        }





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
