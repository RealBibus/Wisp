using System.Numerics;

namespace Wisp.Ignis;

/// <summary>
/// X25519 (RFC 7748) scalar multiplication over Curve25519.
/// Used as the DH function of the Ignis Noise handshake and Double Ratchet.
/// </summary>
public static class X25519
{
    public const int KeySize = 32;

    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger A24 = 121665;

    private static readonly byte[] BasePoint = new byte[KeySize]; // u = 9, little-endian
    static X25519() => BasePoint[0] = 9;

    /// <summary>Public key from a 32-byte private key (clamped internally).</summary>
    public static byte[] PublicKeyFromPrivate(byte[] privateKey)
        => ScalarMult(privateKey, BasePoint);

    /// <summary>Diffie-Hellman shared secret (32 bytes) from our private and their public key.</summary>
    public static byte[] SharedSecret(byte[] privateKey, byte[] publicKey)
        => ScalarMult(privateKey, publicKey);

    public static byte[] GeneratePrivateKey() => RandomBytes(KeySize);

    private static byte[] ScalarMult(byte[] scalar, byte[] point)
    {
        if (scalar.Length != KeySize) throw new ArgumentException("X25519 scalar must be 32 bytes", nameof(scalar));
        if (point.Length != KeySize) throw new ArgumentException("X25519 point must be 32 bytes", nameof(point));

        byte[] k = (byte[])scalar.Clone();
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;

        BigInteger x1 = DecodeU(point);
        BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        BigInteger swap = 0;

        for (int t = 254; t >= 0; t--)
        {
            int kt = (k[t >> 3] >> (t & 7)) & 1;
            swap ^= kt;
            Swap(swap, ref x2, ref x3);
            Swap(swap, ref z2, ref z3);
            swap = kt;

            BigInteger a = Mod(x2 + z2);
            BigInteger aa = Mod(a * a);
            BigInteger b = Mod(x2 - z2);
            BigInteger bb = Mod(b * b);
            BigInteger e = Mod(aa - bb);
            BigInteger c = Mod(x3 + z3);
            BigInteger d = Mod(x3 - z3);
            BigInteger da = Mod(d * a);
            BigInteger cb = Mod(c * b);
            BigInteger dacb = Mod(da + cb);

            x3 = Mod(dacb * dacb);
            z3 = Mod(x1 * Mod(da - cb) * Mod(da - cb));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + A24 * e));
        }

        Swap(swap, ref x2, ref x3);
        Swap(swap, ref z2, ref z3);

        BigInteger result = Mod(x2 * BigInteger.ModPow(z2, P - 2, P));
        return EncodeU(result);
    }

    private static void Swap(BigInteger swap, ref BigInteger a, ref BigInteger b)
    {
        if (swap == 1) (a, b) = (b, a);
    }

    private static BigInteger Mod(BigInteger v)
    {
        v %= P;
        return v.Sign < 0 ? v + P : v;
    }

    private static BigInteger DecodeU(byte[] point)
    {
        byte[] tmp = (byte[])point.Clone();
        tmp[31] &= 127; // mask the high bit of u
        return FromLe(tmp);
    }

    private static byte[] EncodeU(BigInteger v)
    {
        byte[] bytes = v.ToByteArray(); // little-endian, may carry a sign byte
        Array.Resize(ref bytes, KeySize);
        return bytes;
    }

    private static BigInteger FromLe(byte[] le)
    {
        byte[] tmp = new byte[le.Length + 1];
        Array.Copy(le, tmp, le.Length);
        return new BigInteger(tmp);
    }

    internal static byte[] RandomBytes(int length)
    {
        byte[] bytes = new byte[length];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return bytes;
    }
}
