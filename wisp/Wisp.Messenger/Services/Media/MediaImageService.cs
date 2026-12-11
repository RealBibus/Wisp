using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;

namespace Wisp.Services;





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
                "Downloads", "Wisp Desktop");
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

        byte[]? bytes = await DownloadAsync(url, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return null;



        Bitmap? image = await Task.Run(() => Decode(bytes), ct).ConfigureAwait(false);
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
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            WireCrypto.Apply(request);
            using HttpResponseMessage response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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
            // Ignis Cloud: ответ мог прийти в ign2-конверте — расшифровываем до кэша.
            byte[] bytes = WireCrypto.OpenIfSealed("GET", url, output.ToArray());
            if (bytes.Length == 0) return Array.Empty<byte>();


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
            string sidecar = candidate + ".wisp-url";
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
        using var wireRequest = new HttpRequestMessage(HttpMethod.Get, url);
        WireCrypto.Apply(wireRequest);
        using HttpResponseMessage response = await Http
            .SendAsync(wireRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        // Уникальный temp: две параллельные загрузки одного файла (превью + инлайн)
        // иначе блокировали друг друга на общем .part («being used by another process»).
        string temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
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
        // Ignis Cloud: расшифровываем ign2-конверт, на диск кладём уже открытый файл.
        byte[] downloaded = await File.ReadAllBytesAsync(temp, ct).ConfigureAwait(false);
        byte[] plain = WireCrypto.OpenIfSealed("GET", url, downloaded);
        if (!ReferenceEquals(plain, downloaded)) await File.WriteAllBytesAsync(temp, plain, ct).ConfigureAwait(false);
        File.Move(temp, target, true);
        WriteSidecar(target, CacheKey(url));
        progress?.Report(100);
        return target;
    }

    /// <summary>
    /// Записывает скрытый sidecar-файл. Файл .wisp-url уже скрыт атрибутом Hidden —
    /// обычная запись в него падает с Access denied, поэтому атрибут сбрасывается.
    /// </summary>
    private static void WriteSidecar(string target, string marker)
    {
        string sidecar = target + ".wisp-url";
        try
        {
            if (File.Exists(sidecar))
                File.SetAttributes(sidecar, System.IO.FileAttributes.Normal);
            File.WriteAllText(sidecar, marker);
            HideFile(sidecar);
        }
        catch
        {
            // sidecar нужен только для повторного использования кэша
        }
    }






    public static (long Bytes, int Files) EstimateMediaCache()
    {
        long total = 0;
        int files = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(DownloadsDirectory))
            {
                try
                {
                    string name = Path.GetFileName(file);
                    if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.EndsWith(".wisp-url", StringComparison.OrdinalIgnoreCase))
                    {
                        HideFile(file);
                        continue;
                    }
                    string sidecar = file + ".wisp-url";
                    if (!File.Exists(sidecar)) continue;
                    HideFile(sidecar);
                    total += new FileInfo(file).Length;
                    files++;
                }
                catch {   }
            }
        }
        catch {   }
        return (total, files);
    }

    private static void HideFile(string path)
    {
        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
        catch {   }
    }


    public void ClearInMemory()
    {
        _images.Clear();
        _bytes.Clear();
    }




    public static int ClearCachedFiles()
    {
        int removed = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(DownloadsDirectory))
            {
                try
                {
                    if (file.EndsWith(".wisp-url", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(file);
                        continue;
                    }
                    string sidecar = file + ".wisp-url";
                    if (File.Exists(sidecar))
                    {
                        File.Delete(sidecar);
                        File.Delete(file);
                        removed++;
                    }
                }
                catch
                {

                }
            }
        }
        catch
        {

        }
        return removed;
    }

    public async Task<Bitmap?> LoadFromFileAsync(string path, int maxDimension = 1920, CancellationToken ct = default)    {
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
