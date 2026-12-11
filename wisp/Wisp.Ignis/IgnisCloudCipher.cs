using System;

namespace Wisp.Ignis;

/// <summary>
/// Прикладное шифрование Ignis Cloud: клиент↔сервер (REST) поверх транспортного
/// канала. Ключ выводится из chain key Noise-хендшейка (IgnisHandshake.ExportRestKey),
/// формат фрейма: nonce24 || ciphertext || tag, маркер "ign2:" + base64(frame),
/// AAD = "&lt;METHOD&gt; &lt;path без query&gt;".
/// </summary>
public static class IgnisCloudCipher
{
    public const string Marker = "ign2:";

    public const string KeyInfo = "ignis-rest-v1";

    /// <summary>Выводит REST-ключ Ignis Cloud из chain key хендшейка (HKDF-SHA256, salt = "ignis-rest-v1").</summary>
    public static byte[] DeriveRestKey(byte[] handshakeChainKey)
        => Hkdf.DeriveKey(handshakeChainKey, 32,
            System.Text.Encoding.UTF8.GetBytes(KeyInfo), Array.Empty<byte>());

    /// <summary>Шифрует текст в ign2:-конверт со случайным nonce.</summary>
    public static string SealText(byte[] key, string plaintext, ReadOnlySpan<byte> aad)
    {
        byte[] nonce = new byte[24];
        System.Security.Cryptography.RandomNumberGenerator.Fill(nonce);
        byte[] ciphertext = XChaCha20Poly1305.Encrypt(
            key, nonce, System.Text.Encoding.UTF8.GetBytes(plaintext), aad);
        byte[] frame = new byte[24 + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, frame, 0, 24);
        Buffer.BlockCopy(ciphertext, 0, frame, 24, ciphertext.Length);
        return Marker + Convert.ToBase64String(frame);
    }

    /// <summary>Расшифровывает ign2:-конверт. Бросает исключение при повреждении.</summary>
    public static string OpenText(byte[] key, string envelope, ReadOnlySpan<byte> aad)
    {
        byte[] frame = Convert.FromBase64String(envelope[Marker.Length..].Trim());
        return System.Text.Encoding.UTF8.GetString(Open(key, frame, aad));
    }

    /// <summary>
    /// Расшифровывает бинарный фрейм nonce24 || ct || tag.
    /// Возвращает null, если фрейм не является ign2-конвертом.
    /// </summary>
    public static bool TryOpen(byte[] key, byte[] frame, ReadOnlySpan<byte> aad, out byte[] plaintext)
    {
        plaintext = Array.Empty<byte>();
        if (frame.Length < 40) return false;
        try
        {
            byte[] nonce = frame.AsSpan(0, 24).ToArray();
            plaintext = XChaCha20Poly1305.Decrypt(key, nonce, frame.AsSpan(24), aad);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static byte[] Open(byte[] key, byte[] frame, ReadOnlySpan<byte> aad)
    {
        if (frame.Length < 40)
            throw new InvalidOperationException("Malformed ignis cloud frame.");
        byte[] nonce = frame.AsSpan(0, 24).ToArray();
        return XChaCha20Poly1305.Decrypt(key, nonce, frame.AsSpan(24), aad);
    }

    /// <summary>AAD REST-запроса/ответа: "METHOD path" (path без query).</summary>
    public static byte[] RestAad(string method, string path)
    {
        string p = path.StartsWith('/') ? path : "/" + path;
        int q = p.IndexOf('?');
        if (q >= 0) p = p[..q];
        return System.Text.Encoding.UTF8.GetBytes(method.ToUpperInvariant() + " " + p);
    }

    /// <summary>AAD multipart-части: "part:path" (path без query, с ведущим слэшем).</summary>
    public static byte[] PartAad(string path)
    {
        string p = path.StartsWith('/') ? path : "/" + path;
        int q = p.IndexOf('?');
        if (q >= 0) p = p[..q];
        return System.Text.Encoding.UTF8.GetBytes("part:" + p);
    }

    /// <summary>Шифрует содержимое multipart-части (сервер разворачивает IgnisCloudParts).</summary>
    public static string SealPart(byte[] key, string path, byte[] plaintext)
    {
        byte[] nonce = new byte[24];
        System.Security.Cryptography.RandomNumberGenerator.Fill(nonce);
        byte[] ciphertext = XChaCha20Poly1305.Encrypt(key, nonce, plaintext, PartAad(path));
        byte[] frame = new byte[24 + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, frame, 0, 24);
        Buffer.BlockCopy(ciphertext, 0, frame, 24, ciphertext.Length);
        return Marker + Convert.ToBase64String(frame);
    }

    public static string Fingerprint(byte[] key)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key))[..8];
}
