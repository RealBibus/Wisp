using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GoPing.Services;

/// <summary>
/// Downloads chat media and turns it into a WPF-friendly bitmap. Loading bytes
/// through a stream (instead of binding Image.Source directly to a remote Uri)
/// works for WebP, JPEG and PNG on every supported Windows build.
/// </summary>
public sealed class MediaImageService
{
    private const int MaxCachedImages = 96;

    // Large uploads are now allowed up to 500 MB, so downloads need room to finish.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    /// <summary>All media saved by the user ends up in Downloads\GoPing Desktop.</summary>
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
    private readonly ConcurrentDictionary<string, BitmapImage> _images = new();

    /// <summary>Returns a frozen bitmap that is safe to use from any UI element.</summary>
    public async Task<BitmapImage?> LoadAsync(string url, int maxDimension = 1920, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        string key = $"{url}|{Math.Max(1, maxDimension)}";
        if (_images.TryGetValue(key, out BitmapImage? cached)) return cached;

        byte[]? bytes = await DownloadAsync(url, ct).ConfigureAwait(true);
        if (bytes is null || bytes.Length == 0) return null;

        BitmapImage? image = Decode(bytes, Math.Max(1, maxDimension));
        if (image is not null)
        {
            TrimCacheIfNeeded();
            _images[key] = image;
        }
        return image;
    }

    /// <summary>Returns the original bytes, used by thumbnails and voice playback.</summary>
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

    /// <summary>
    /// Returns a previously saved local copy for this URL, so opening the same
    /// media twice never downloads it again.
    /// </summary>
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

    /// <summary>
    /// Streams a media file straight into Downloads\GoPing Desktop and reports
    /// progress. A temporary .part file is used so a failed transfer never leaves
    /// a truncated media file behind.
    /// </summary>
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

    private static string SafeSavedName(string fileName)
    {
        string safe = MediaCompressionService.SafeFileName(
            string.IsNullOrWhiteSpace(fileName) ? "media" : fileName);
        return string.IsNullOrWhiteSpace(Path.GetExtension(safe)) ? safe + ".bin" : safe;
    }

    private static string CacheKey(string url)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(hash)[..32];
    }

    /// <summary>Decodes a media file that was already saved into Downloads\GoPing Desktop.</summary>
    public async Task<BitmapImage?> LoadFromFileAsync(string path, int maxDimension = 1920, CancellationToken ct = default)
    {
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            return Decode(bytes, Math.Max(1, maxDimension));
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

    private void TrimCacheIfNeeded()
    {
        if (_images.Count < MaxCachedImages && _bytes.Count < MaxCachedImages) return;
        _images.Clear();
        _bytes.Clear();
    }

    private static BitmapImage? Decode(byte[] bytes, int maxDimension)
    {
        try
        {
            byte[] displayBytes = bytes;
            bool isGif = bytes.Length > 3 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F';

            if (!isGif)
            {
                bool isPng = bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == (byte)'P'
                    && bytes[2] == (byte)'N' && bytes[3] == (byte)'G';

                using var source = new MemoryStream(bytes, writable: false);
                BitmapFrame frame = BitmapFrame.Create(
                    source, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);

                int orientation = ReadOrientation(frame.Metadata as BitmapMetadata);
                double scale = Math.Min(1.0,
                    (double)maxDimension / Math.Max(frame.PixelWidth, frame.PixelHeight));

                if (orientation > 1 || scale < 1.0)
                {
                    var group = new TransformGroup();
                    AddOrientation(group, orientation);
                    if (scale < 1.0) group.Children.Add(new ScaleTransform(scale, scale));

                    var transformed = new TransformedBitmap(frame, group);
                    BitmapEncoder encoder = isPng
                        ? new PngBitmapEncoder()
                        : new JpegBitmapEncoder { QualityLevel = 88 };
                    encoder.Frames.Add(BitmapFrame.Create(transformed));
                    using var output = new MemoryStream();
                    encoder.Save(output);
                    displayBytes = output.ToArray();
                }
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(displayBytes, writable: false);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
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
}
