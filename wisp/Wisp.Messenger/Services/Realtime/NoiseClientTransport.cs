using System.Text;
using System.Text.Json;
using Wisp.Ignis;

namespace Wisp.Services;

/// <summary>
/// Noise-канал клиент↔сервер (протокол Ignis-v1, десктоп = инициатор):
/// XX-хендшейк + XWing к статическим ключам сервера, транспортные фреймы
/// XChaCha20-Poly1305: base64(nonce24 || ciphertext || tag). Совместим с
/// NoiseTransport на сервере (Java) и NoiseClientTransport в web.
/// </summary>
public sealed class NoiseClientTransport
{
    private IgnisHandshake? _handshake;
    private byte[]? _sending;
    private byte[]? _receiving;

    public string M1 { get; }

    /// <summary>REST-ключ Ignis Cloud (null, пока хендшейк не завершён).</summary>
    public byte[]? RestKey { get; private set; }

    private NoiseClientTransport(string m1, IgnisHandshake handshake)
    {
        M1 = m1;
        _handshake = handshake;
    }

    public static NoiseClientTransport Start(byte[] serverX25519Public, byte[] serverXwingPublic)
    {
        // статические ключи клиента эфемерны: аутентификация транспорта — по токену WS
        byte[] staticPrivate = X25519.GeneratePrivateKey();
        using XWingKeyPair pq = XWingKeyPair.Generate();
        IgnisHandshake handshake = IgnisHandshake.CreateInitiator(staticPrivate, serverX25519Public, pq, serverXwingPublic);
        byte[] m1 = handshake.WriteMessage1(ReadOnlySpan<byte>.Empty);
        return new NoiseClientTransport(Convert.ToBase64String(m1), handshake);
    }

    /// <summary>Обрабатывает noise.accept (m2), возвращает base64 message3.</summary>
    public string Accept(string m2Base64)
    {
        IgnisHandshake handshake = _handshake ?? throw new InvalidOperationException("noise: handshake already finished");
        handshake.ReadMessage2(Convert.FromBase64String(m2Base64));
        byte[] m3 = handshake.WriteMessage3(ReadOnlySpan<byte>.Empty);
        // Ignis Cloud: ключ REST-шифрования из chain key, до уничтожения хендшейка
        RestKey = handshake.ExportRestKey();
        (byte[] k1, byte[] k2) = handshake.Split();
        _sending = k1;
        _receiving = k2;
        _handshake = null;
        return Convert.ToBase64String(m3);
    }

    public bool IsReady => _sending is not null && _receiving is not null;

    /// <summary>Шифрует JSON-событие серверу; null если канал не готов.</summary>
    public string? Seal(string json)
    {
        byte[]? sending = _sending;
        if (sending is null) return null;
        byte[] nonce = new byte[24];
        System.Security.Cryptography.RandomNumberGenerator.Fill(nonce);
        byte[] ciphertext = XChaCha20Poly1305.Encrypt(sending, nonce, Encoding.UTF8.GetBytes(json), ReadOnlySpan<byte>.Empty);
        byte[] frame = new byte[24 + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, frame, 0, 24);
        Buffer.BlockCopy(ciphertext, 0, frame, 24, ciphertext.Length);
        return Convert.ToBase64String(frame);
    }

    /// <summary>Расшифровывает {"type":"ne"} фрейм сервера; null при повреждении.</summary>
    public string? Open(string base64)
    {
        byte[]? receiving = _receiving;
        if (receiving is null) return null;
        byte[] frame;
        try
        {
            frame = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
        if (frame.Length < 40) return null;
        try
        {
            byte[] nonce = new byte[24];
            Buffer.BlockCopy(frame, 0, nonce, 0, 24);
            byte[] plain = XChaCha20Poly1305.Decrypt(receiving, nonce,
                frame.AsSpan(24), ReadOnlySpan<byte>.Empty);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }

    public static ServerKeyBundle? ParseBundle(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            string? x = doc.RootElement.TryGetProperty("x25519Pub", out JsonElement xEl) ? xEl.GetString() : null;
            string? w = doc.RootElement.TryGetProperty("xwingPub", out JsonElement wEl) ? wEl.GetString() : null;
            if (string.IsNullOrEmpty(x) || string.IsNullOrEmpty(w)) return null;
            return new ServerKeyBundle(Convert.FromBase64String(x), Convert.FromBase64String(w));
        }
        catch
        {
            return null;
        }
    }

    public readonly record struct ServerKeyBundle(byte[] X25519Public, byte[] XwingPublic);
}
