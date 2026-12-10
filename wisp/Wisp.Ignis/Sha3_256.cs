using System.Security.Cryptography;

namespace Wisp.Ignis;

/// <summary>
/// SHA3-256 (Keccak-f1600) — the XWing combiner hash. Implemented directly because
/// the platform does not expose a SHA3 hash class (only HashAlgorithmName.SHA3_256).
/// Verified against the NIST/Keccak test vectors.
/// </summary>
public static class Sha3_256
{
    private const int Rate = 136; // bytes (1088 bits)

    private static readonly ulong[] RoundConstants =
    [
        0x0000000000000001, 0x0000000000008082, 0x800000000000808a, 0x8000000080008000,
        0x000000000000808b, 0x0000000080000001, 0x8000000080008081, 0x8000000000008009,
        0x000000000000008a, 0x0000000000000088, 0x0000000080008009, 0x000000008000000a,
        0x000000008000808b, 0x800000000000008b, 0x8000000000008089, 0x8000000000008003,
        0x8000000000008002, 0x8000000000000080, 0x000000000000800a, 0x800000008000000a,
        0x8000000080008081, 0x8000000000008080, 0x0000000080000001, 0x8000000080008008,
    ];

    private static readonly int[] PiLane =
    [
        10, 7, 11, 17, 18, 3, 5, 16, 8, 21, 24, 4, 15, 23, 19, 13, 12, 2, 20, 14, 22, 9, 6, 1,
    ];

    private static readonly int[] PiRotation =
    [
        1, 3, 6, 10, 15, 21, 28, 36, 45, 55, 2, 14, 27, 41, 56, 8, 25, 43, 62, 18, 39, 61, 20, 44,
    ];

    public static byte[] Hash(byte[] data)
    {
        ulong[] state = new ulong[25];

        // Absorb with multi-rate padding: 0x06 .. 0x00 .. 0x80.
        for (int offset = 0; offset < data.Length; offset += Rate)
        {
            int block = Math.Min(Rate, data.Length - offset);
            for (int i = 0; i < block; i++)
                state[i >> 3] ^= (ulong)data[offset + i] << ((i & 7) * 8);
            if (block == Rate)
            {
                KeccakF(state);
                continue;
            }
            state[block >> 3] ^= 0x06UL << ((block & 7) * 8);
            state[(Rate >> 3) - 1] ^= 0x8000000000000000UL;
            KeccakF(state);
            return Squeeze(state);
        }

        // Whole number of blocks: append the padding block.
        state[0] ^= 0x06UL;
        state[(Rate >> 3) - 1] ^= 0x8000000000000000UL;
        KeccakF(state);
        return Squeeze(state);
    }

    private static byte[] Squeeze(ulong[] state)
    {
        byte[] hash = new byte[32];
        for (int i = 0; i < 32; i++)
            hash[i] = (byte)(state[i >> 3] >> ((i & 7) * 8));
        return hash;
    }

    private static void KeccakF(ulong[] a)
    {
        Span<ulong> bc = stackalloc ulong[5];
        for (int round = 0; round < 24; round++)
        {
            for (int i = 0; i < 5; i++)
                bc[i] = a[i] ^ a[i + 5] ^ a[i + 10] ^ a[i + 15] ^ a[i + 20];

            for (int i = 0; i < 5; i++)
            {
                ulong t = bc[(i + 4) % 5] ^ RotateLeft(bc[(i + 1) % 5], 1);
                for (int j = 0; j < 25; j += 5) a[j + i] ^= t;
            }

            ulong temp = a[1];
            for (int i = 0; i < 24; i++)
            {
                int j = PiLane[i];
                ulong next = a[j];
                a[j] = RotateLeft(temp, PiRotation[i]);
                temp = next;
            }

            for (int j = 0; j < 25; j += 5)
            {
                for (int i = 0; i < 5; i++) bc[i] = a[j + i];
                for (int i = 0; i < 5; i++) a[j + i] ^= ~bc[(i + 1) % 5] & bc[(i + 2) % 5];
            }

            a[0] ^= RoundConstants[round];
        }
    }

    private static ulong RotateLeft(ulong value, int offset) => (value << offset) | (value >> (64 - offset));
}
