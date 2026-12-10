using System.Security.Cryptography;

namespace Wisp.Ignis;

/// <summary>HKDF-SHA256 helpers (RFC 5869) used for all Ignis key derivation.</summary>
public static class Hkdf
{
    public static byte[] DeriveKey(byte[] ikm, int length, byte[]? salt, byte[]? info)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, length, salt, info);

    /// <summary>Noise-style split: derives two independent 32-byte keys from a chain key.</summary>
    public static (byte[] first, byte[] second) DeriveTwo(byte[] ikm, byte[]? salt)
    {
        byte[] okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 64, salt, null);
        return (okm[..32], okm[32..]);
    }
}
