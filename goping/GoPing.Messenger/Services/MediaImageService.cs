using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;

namespace GoPing.Services;

/// <summary>
/// Downloads chat media, caches the bytes and decodes images into Avalonia bitmaps.
/// Files already saved by the user are reused instead of being downloaded again.
/// </summary>
public sealed class MediaImageService
{
    private const int MaxCachedImages = 96;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static string DownloadsDirectory
    {
        get
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "GoPing Desktop");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    private readonly ConcurrentDictionary<string, byte[]> _bytes = new();
    private readonly ConcurrentDictionary<string, Bitmap> _images = new();

    public async Task<Bitmap?> LoadAsync(string url, int maxDimension = 1920, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        string key = $"{url}|{Math.Max(1, maxDimension)}";
        if (_images.TryGetValue(key, out Bitmap? cached)) return cached;

        byte[]? bytes = await DownloadAsync(url, ct).ConfigureAwait(true);
        if (bytes is null || bytes.Length == 0) return null;

        Bitmap? image = Decode(bytes);
        if (image is not null)
        {
            TrimCacheIfNeeded();
            _images[key] = image;
        }
        return image;
    }

    public Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
        => DownloadAsync(url, null, ct);

    public async Task<byte[]> DownloadAsync(string url, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return Array.Empty<byte>();
        if (_bytes.TryGetValue(url, out byte[]? cached))
        {
            progress?.Report(100);
            return cached;
        }

        try
        {
            progress?.Report(0);
            using HttpResponseMessage response = await Http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total is > 0) progress?.Report(Math.Min(100, readTotal * 100.0 / total.Value));
            }
            byte[] bytes = output.ToArray();
            if (bytes.Length == 0) return Array.Empty<byte>();

            // Do not keep 500 MB payloads in memory just to cache thumbnails.
            if (bytes.Length <= 16L * 1024 * 1024)
            {
                TrimCacheIfNeeded();
                _bytes[url] = bytes;
            }
            progress?.Report(100);
            return bytes;
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    public string? TryGetCachedFilePath(string url, string fileName)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        string marker = CacheKey(url);
        string safe = SafeSavedName(fileName);
        string directory = DownloadsDirectory;
        string stem = Path.GetFileNameWithoutExtension(safe);
        string extension = Path.GetExtension(safe);

        string candidate = Path.Combine(directory, safe);
        for (int i = 0; ; i++)
        {
            string sidecar = candidate + ".goping-url";
            if (File.Exists(candidate) && File.Exists(sidecar)
                && string.Equals(File.ReadAllText(sidecar), marker, StringComparison.Ordinal))
            {
                return candidate;
            }
            if (!File.Exists(candidate)) return null;
            candidate = Path.Combine(directory, $"{stem} ({i + 1}){extension}");
        }
    }

    public async Task<string> DownloadToFileAsync(
        string url, string fileName, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("Empty media URL.");

        string cached = TryGetCachedFilePath(url, fileName) ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(cached))
        {
            progress?.Report(100);
            return cached;
        }

        string safe = SafeSavedName(fileName);
        string directory = DownloadsDirectory;
        string stem = Path.GetFileNameWithoutExtension(safe);
        string extension = Path.GetExtension(safe);
        string target = Path.Combine(directory, safe);
        for (int i = 1; File.Exists(target); i++)
            target = Path.Combine(directory, $"{stem} ({i}){extension}");

        progress?.Report(0);
        using HttpResponseMessage response = await Http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        string temp = target + ".part";
        await using (Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write,
                         FileShare.None, 81920, true))
        {
            byte[] buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total is > 0) progress?.Report(Math.Min(100, readTotal * 100.0 / total.Value));
            }
        }
        File.Move(temp, target, true);
        File.WriteAllText(target + ".goping-url", CacheKey(url));
        progress?.Report(100);
        return target;
    }

    public async Task<Bitmap?> LoadFromFileAsync(string path, int maxDimension = 1920, CancellationToken ct = default)
    {
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            return Decode(bytes);
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        _bytes.Clear();
        _images.Clear();
    }

    private static string SafeSavedName(string fileName)
    {
        string safe = MediaCompressionService.SafeFileName(
            string.IsNullOrWhiteSpace(fileName) ? "media" : fileName);
        return string.IsNullOrWhiteSpace(Path.GetExtension(safe)) ? safe + ".bin" : safe;
    }

    private static string CacheKey(string url)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32];

    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            return new Bitmap(new MemoryStream(bytes, writable: false));
        }
        catch
        {
            return null;
        }
    }

    private void TrimCacheIfNeeded()
    {
        if (_images.Count < MaxCachedImages && _bytes.Count < MaxCachedImages) return;
        _images.Clear();
        _bytes.Clear();
    }
}
