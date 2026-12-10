using System.Security.Cryptography;
using System.Text;

namespace Wisp.Ignis;

/// <summary>
/// XWing: hybrid post-quantum KEM combining ML-KEM-768 with X25519
/// (SHA3-256 combiner, per draft-connolly-cfrg-xwing-kem).
/// The classical and post-quantum secrets are only ever combined here, so a break
/// of either primitive alone does not break the session key.
/// </summary>
public sealed class XWingKeyPair : IDisposable
{
    public const int PublicKeySize = XWing.EncapsulationKeySize;  // 1184 + 32
    public const int CiphertextSize = XWing.CiphertextSize;       // 1088 + 32

    private MLKem? _mlkem;
    private readonly byte[] _xPrivate;
    private readonly byte[] _xPublic;
    private readonly byte[] _publicKey;
    private readonly byte[] _decapsulationKey;

    private XWingKeyPair(MLKem mlkem, byte[] xPrivate, byte[] xPublic)
    {
        _mlkem = mlkem;
        _xPrivate = xPrivate;
        _xPublic = xPublic;
        byte[] mlkemEk = mlkem.ExportEncapsulationKey();
        _publicKey = [.. mlkemEk, .. xPublic];
        _decapsulationKey = [.. mlkem.ExportDecapsulationKey(), .. xPrivate, .. _publicKey];
    }

    private XWingKeyPair(MLKem mlkem, byte[] xPrivate, byte[] xPublic, byte[] publicKey)
    {
        _mlkem = mlkem;
        _xPrivate = xPrivate;
        _xPublic = xPublic;
        _publicKey = publicKey;
        _decapsulationKey = [.. mlkem.ExportDecapsulationKey(), .. xPrivate, .. _publicKey];
    }

    public byte[] PublicKey => _publicKey;
    public byte[] DecapsulationKey => _decapsulationKey;

    public static XWingKeyPair Generate()
    {
        MLKem mlkem = MLKem.GenerateKey(MLKemAlgorithm.MLKem768);
        byte[] xPrivate = X25519.GeneratePrivateKey();
        byte[] xPublic = X25519.PublicKeyFromPrivate(xPrivate);
        return new XWingKeyPair(mlkem, xPrivate, xPublic);
    }

    public static XWingKeyPair Import(byte[] decapsulationKey)
    {
        if (decapsulationKey.Length != XWing.DecapsulationKeySize)
            throw new ArgumentException("Ignis: invalid XWing decapsulation key length", nameof(decapsulationKey));
        MLKem mlkem = MLKem.ImportDecapsulationKey(MLKemAlgorithm.MLKem768, decapsulationKey.AsSpan(0, XWing.MlKemDecapsulationKeySize));
        byte[] xPrivate = decapsulationKey[XWing.MlKemDecapsulationKeySize..(XWing.MlKemDecapsulationKeySize + 32)];
        byte[] publicKey = decapsulationKey[(XWing.MlKemDecapsulationKeySize + 32)..];
        byte[] xPublic = publicKey[XWing.MlKemEncapsulationKeySize..];
        return new XWingKeyPair(mlkem, xPrivate, xPublic, publicKey);
    }

    /// <summary>Encapsulates against a peer public key: returns (sharedSecret, ciphertext).</summary>
    public static (byte[] SharedSecret, byte[] Ciphertext) Encapsulate(byte[] peerPublicKey)
    {
        if (peerPublicKey.Length != PublicKeySize)
            throw new ArgumentException("Ignis: invalid XWing public key length", nameof(peerPublicKey));

        byte[] mlkemEk = peerPublicKey[..XWing.MlKemEncapsulationKeySize];
        byte[] peerXPublic = peerPublicKey[XWing.MlKemEncapsulationKeySize..];

        using MLKem peerKem = MLKem.ImportEncapsulationKey(MLKemAlgorithm.MLKem768, mlkemEk);
        peerKem.Encapsulate(out byte[] ctM, out byte[] ssM); // order: ciphertext, shared secret

        byte[] xPrivate = X25519.GeneratePrivateKey();
        byte[] ctX = X25519.PublicKeyFromPrivate(xPrivate);
        byte[] ssX = X25519.SharedSecret(xPrivate, peerXPublic);

        byte[] sharedSecret = Combine(ssM, ssX, ctM, ctX, mlkemEk, peerXPublic);
        byte[] ciphertext = [.. ctM, .. ctX];
        return (sharedSecret, ciphertext);
    }

    /// <summary>Decapsulates a ciphertext produced against our public key.</summary>
    public byte[] Decapsulate(byte[] ciphertext)
    {
        if (ciphertext.Length != CiphertextSize)
            throw new ArgumentException("Ignis: invalid XWing ciphertext length", nameof(ciphertext));

        byte[] ctM = ciphertext[..XWing.MlKemCiphertextSize];
        byte[] ctX = ciphertext[XWing.MlKemCiphertextSize..];

        byte[] ssM = Mlkem.Decapsulate(ctM);
        byte[] ssX = X25519.SharedSecret(_xPrivate, ctX);

        byte[] mlkemEk = _publicKey[..XWing.MlKemEncapsulationKeySize];
        byte[] pkX = _publicKey[XWing.MlKemEncapsulationKeySize..];
        return Combine(ssM, ssX, ctM, ctX, mlkemEk, pkX);
    }

    private static byte[] Combine(byte[] ssM, byte[] ssX, byte[] ctM, byte[] ctX, byte[] pkM, byte[] pkX)
        => Sha3_256.Hash([.. ssM, .. ssX, .. ctM, .. ctX, .. pkM, .. pkX]);

    private MLKem Mlkem => _mlkem ?? throw new ObjectDisposedException(nameof(XWingKeyPair));

    public void Dispose()
    {
        _mlkem?.Dispose();
        _mlkem = null;
        CryptographicOperations.ZeroMemory(_xPrivate);
    }
}

public static class XWing
{
    public const int MlKemEncapsulationKeySize = 1184;
    public const int MlKemDecapsulationKeySize = 2400;
    public const int MlKemCiphertextSize = 1088;
    public const int X25519KeySize = 32;
    public const int EncapsulationKeySize = MlKemEncapsulationKeySize + X25519KeySize;
    public const int CiphertextSize = MlKemCiphertextSize + X25519KeySize;
    public const int DecapsulationKeySize = MlKemDecapsulationKeySize + X25519KeySize + EncapsulationKeySize;
}
