using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;

namespace GoPing.Services;

/// <summary>
/// Downloads voice notes with the same HttpClient that is used for the rest of
/// the API. WebView2 then plays a Blob URL built from these bytes: no remote
/// URL zone checks, no localhost rewrite issues, no CORS problems.
/// </summary>
public sealed class VoiceAudioCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly ConcurrentDictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<byte[]> GetAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Voice URL is required.", nameof(url));
        if (_cache.TryGetValue(url, out byte[]? cached)) return cached;

        using HttpResponseMessage response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length == 0) throw new InvalidOperationException("The voice file is empty.");

        _cache[url] = bytes;
        return bytes;
    }

    public static string MimeForUrl(string url)
    {
        string extension = Path.GetExtension(url.Split('?')[0]).ToLowerInvariant();
        return extension switch
        {
            ".ogg" => "audio/ogg",
            ".mp3" => "audio/mpeg",
            ".m4a" or ".mp4" => "audio/mp4",
            ".wav" => "audio/wav",
            ".opus" => "audio/ogg; codecs=opus",
            _ => "audio/webm; codecs=opus"
        };
    }

    public void Clear() => _cache.Clear();
}
