using System.Security.Cryptography;

namespace Wisp.Ignis;

/// <summary>
/// XChaCha20-Poly1305 AEAD (draft-irtf-cfrg-xchacha): a 24-byte nonce is split into
/// a 16-byte HChaCha20 part (derives the subkey) and an 8-byte AEAD nonce part
/// (padded to the IETF 96-bit form). Stream cipher and Poly1305 come from the
/// platform ChaCha20Poly1305 implementation.
/// </summary>
public static class XChaCha20Poly1305
{
    public const int KeySize = 32;
    public const int NonceSize = 24;
    public const int TagSize = 16;

    public static byte[] Encrypt(byte[] key, byte[] nonce24, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        Validate(key, nonce24);
        byte[] subkey = HChaCha20.DeriveSubkey(key, nonce24.AsSpan(0, 16).ToArray());
        byte[] nonce12 = ToIetfNonce(nonce24);
        using ChaCha20Poly1305 aead = new(subkey);
        byte[] body = new byte[plaintext.Length];
        byte[] tag = new byte[TagSize];
        aead.Encrypt(nonce12, plaintext.ToArray(), body, tag, associatedData.ToArray());
        byte[] ciphertext = new byte[body.Length + TagSize];
        body.CopyTo(ciphertext, 0);
        tag.CopyTo(ciphertext, body.Length);
        return ciphertext;
    }

    public static byte[] Decrypt(byte[] key, byte[] nonce24, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        Validate(key, nonce24);
        if (ciphertext.Length < TagSize) throw new CryptographicException("Ignis: ciphertext too short");
        byte[] subkey = HChaCha20.DeriveSubkey(key, nonce24.AsSpan(0, 16).ToArray());
        byte[] nonce12 = ToIetfNonce(nonce24);
        using ChaCha20Poly1305 aead = new(subkey);
        byte[] body = ciphertext[..^TagSize].ToArray();
        byte[] tag = ciphertext[^TagSize..].ToArray();
        byte[] plaintext = new byte[body.Length];
        aead.Decrypt(nonce12, body, tag, plaintext, associatedData.ToArray());
        return plaintext;
    }

    private static byte[] ToIetfNonce(byte[] nonce24)
    {
        byte[] nonce12 = new byte[12];
        nonce24.AsSpan(16, 8).CopyTo(nonce12.AsSpan(4));
        return nonce12;
    }

    private static void Validate(byte[] key, byte[] nonce24)
    {
        if (key.Length != KeySize) throw new ArgumentException("Ignis: XChaCha20 key must be 32 bytes", nameof(key));
        if (nonce24.Length != NonceSize) throw new ArgumentException("Ignis: XChaCha20 nonce must be 24 bytes", nameof(nonce24));
    }
}

/// <summary>HChaCha20: derives a 32-byte subkey from a key and a 16-byte nonce (no feed-forward).</summary>
public static class HChaCha20
{
    public static byte[] DeriveSubkey(byte[] key32, byte[] nonce16)
    {
        if (key32.Length != 32) throw new ArgumentException("Ignis: HChaCha20 key must be 32 bytes", nameof(key32));
        if (nonce16.Length != 16) throw new ArgumentException("Ignis: HChaCha20 nonce must be 16 bytes", nameof(nonce16));

        Span<uint> s = stackalloc uint[16];
        s[0] = 0x61707865;
        s[1] = 0x3320646e;
        s[2] = 0x79622d32;
        s[3] = 0x6b206574;
        for (int i = 0; i < 8; i++) s[4 + i] = ReadLE(key32, i * 4);
        for (int i = 0; i < 4; i++) s[12 + i] = ReadLE(nonce16, i * 4);

        for (int round = 0; round < 10; round++)
        {
            QuarterRound(s, 0, 4, 8, 12);
            QuarterRound(s, 1, 5, 9, 13);
            QuarterRound(s, 2, 6, 10, 14);
            QuarterRound(s, 3, 7, 11, 15);
            QuarterRound(s, 0, 5, 10, 15);
            QuarterRound(s, 1, 6, 11, 12);
            QuarterRound(s, 2, 7, 8, 13);
            QuarterRound(s, 3, 4, 9, 14);
        }

        byte[] result = new byte[32];
        for (int i = 0; i < 4; i++) WriteLE(result, i * 4, s[i]);
        for (int i = 0; i < 4; i++) WriteLE(result, 16 + i * 4, s[12 + i]);
        return result;
    }

    private static void QuarterRound(Span<uint> s, int a, int b, int c, int d)
    {
        s[a] += s[b]; s[d] ^= s[a]; s[d] = System.Numerics.BitOperations.RotateLeft(s[d], 16);
        s[c] += s[d]; s[b] ^= s[c]; s[b] = System.Numerics.BitOperations.RotateLeft(s[b], 12);
        s[a] += s[b]; s[d] ^= s[a]; s[d] = System.Numerics.BitOperations.RotateLeft(s[d], 8);
        s[c] += s[d]; s[b] ^= s[c]; s[b] = System.Numerics.BitOperations.RotateLeft(s[b], 7);
    }

    private static uint ReadLE(byte[] b, int offset)
        => (uint)(b[offset] | (b[offset + 1] << 8) | (b[offset + 2] << 16) | (b[offset + 3] << 24));

    private static void WriteLE(byte[] b, int offset, uint value)
    {
        b[offset] = (byte)value;
        b[offset + 1] = (byte)(value >> 8);
        b[offset + 2] = (byte)(value >> 16);
        b[offset + 3] = (byte)(value >> 24);
    }
}
