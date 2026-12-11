using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;

namespace Wisp.Services;






public sealed class VoiceAudioCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly ConcurrentDictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<byte[]> GetAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Voice URL is required.", nameof(url));
        if (_cache.TryGetValue(url, out byte[]? cached)) return cached;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        WireCrypto.Apply(request);
        using HttpResponseMessage response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        byte[] sealedBytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        // Ignis Cloud: расшифровываем ign2-конверт до кэша и воспроизведения.
        byte[] bytes = WireCrypto.OpenIfSealed("GET", url, sealedBytes);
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
