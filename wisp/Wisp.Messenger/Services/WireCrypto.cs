using System;
using System.Net.Http;
using System.Text;
using Wisp.Ignis;

namespace Wisp.Services;

/// <summary>
/// Игнис-Cloud сессия для загрузчиков медиа (ImageCache, VoiceAudioCache и т.д.):
/// добавляет заголовки X-Ignis-Cloud / X-Ignis-Session к запросам за /media/ и /api/
/// и расшифровывает ign2-ответы. Наполняется из ApiClient при noise.ready.
/// </summary>
public static class WireCrypto
{
    private static volatile Tuple<byte[], string>? _ctx;

    public static void Set(byte[] key, string sid) => _ctx = Tuple.Create((byte[])key.Clone(), sid);

    public static void Clear(string? sid)
    {
        if (sid is null || _ctx?.Item2 == sid) _ctx = null;
    }

    public static bool Active => _ctx is not null;

    public static void Apply(HttpRequestMessage request)
    {
        Tuple<byte[], string>? ctx = _ctx;
        string? path = request.RequestUri?.AbsolutePath;
        if (ctx is null || path is null) return;
        if (!path.StartsWith("/media/", StringComparison.Ordinal)
            && !path.StartsWith("/api/", StringComparison.Ordinal)) return;
        request.Headers.TryAddWithoutValidation("X-Ignis-Cloud", "v1");
        request.Headers.TryAddWithoutValidation("X-Ignis-Session", ctx.Item2);
    }

    /// <summary>Расшифровывает ign2-ответ; не-конверт возвращается как есть.</summary>
    public static byte[] OpenIfSealed(string method, string url, byte[] body)
    {
        Tuple<byte[], string>? ctx = _ctx;
        if (ctx is null || body.Length <= 5) return body;
        if (!IsMarker(body)) return body;
        try
        {
            string text = Encoding.UTF8.GetString(body);
            byte[] frame = Convert.FromBase64String(text.Substring(5).Trim());
            string path = new Uri(url).AbsolutePath;
            byte[] aad = Encoding.UTF8.GetBytes(method.ToUpperInvariant() + " " + path);
            return IgnisCloudCipher.Open(ctx.Item1, frame, aad);
        }
        catch
        {
            return body;
        }
    }

    private static bool IsMarker(byte[] body)
        => body[0] == (byte)'i' && body[1] == (byte)'g' && body[2] == (byte)'n'
           && body[3] == (byte)'2' && body[4] == (byte)':';
}
