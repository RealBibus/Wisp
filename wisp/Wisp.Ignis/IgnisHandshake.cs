using System.Security.Cryptography;
using System.Text;

namespace Wisp.Ignis;

/// <summary>
/// Ignis handshake: Noise XX built on X25519, with a XWing (hybrid PQ) static KEM
/// bound into the third message and its shared secret mixed into the handshake key.
/// Message 1: -> e
/// Message 2: <- e, ee, s, es
/// Message 3: -> s, se, [XWing encapsulation to the responder's static PQ key], pq
/// After the handshake both sides call Split() and hand the two cipher states to the Double Ratchet.
/// </summary>
public sealed class IgnisHandshake
{
    public const string ProtocolName = "Ignis-v1";

    private readonly bool _initiator;
    private readonly byte[] _staticPrivate;
    private readonly byte[] _staticPublic;
    private readonly XWingKeyPair _pqStatic;
    private byte[]? _pqRemoteStatic;

    private byte[] _h;
    private byte[] _ck;
    private CipherState _cipher = new();
    private byte[]? _ephemeralPrivate;
    private byte[]? _remoteEphemeral;
    private byte[]? _remoteStatic;

    private IgnisHandshake(bool initiator, byte[] staticPrivate, byte[] staticPublic, XWingKeyPair pqStatic, byte[]? pqRemoteStatic)
    {
        _initiator = initiator;
        _staticPrivate = staticPrivate;
        _staticPublic = staticPublic;
        _pqStatic = pqStatic;
        _pqRemoteStatic = pqRemoteStatic;
        // Noise: h = protocol name (zero-padded to 32 bytes), ck = h.
        _h = new byte[32];
        Encoding.UTF8.GetBytes(ProtocolName).CopyTo(_h, 0);
        _ck = (byte[])_h.Clone();
    }

    public static IgnisHandshake CreateInitiator(byte[] staticPrivate, byte[] remoteStaticPublic, XWingKeyPair pqStatic, byte[] peerPqStaticPublicKey)
        => new(true, staticPrivate, X25519.PublicKeyFromPrivate(staticPrivate), pqStatic, peerPqStaticPublicKey);

    public static IgnisHandshake CreateResponder(byte[] staticPrivate, XWingKeyPair pqStatic)
        => new(false, staticPrivate, X25519.PublicKeyFromPrivate(staticPrivate), pqStatic, null);

    /// <summary>Responder с заранее заданной эфемеркой (для детерминированных тестов).</summary>
    public static IgnisHandshake CreateResponderWithEphemeral(byte[] staticPrivate, XWingKeyPair pqStatic, byte[] ephemeralPrivate)
        => new(false, staticPrivate, X25519.PublicKeyFromPrivate(staticPrivate), pqStatic, null) { _ephemeralPrivate = (byte[])ephemeralPrivate.Clone() };

    public byte[] RemoteStaticKey => (byte[])_remoteStatic!.Clone();


    private void MixHash(ReadOnlySpan<byte> data)
    {
        byte[] input = [.. _h, .. data.ToArray()];
        _h = SHA256.HashData(input);
    }

    private void MixKey(byte[] ikm)
    {
        (_ck, byte[] tempK) = Hkdf.DeriveTwo(_ck, ikm);
        _cipher.InitializeKey(tempK);
    }

    // ---- message 1: -> e ----
    public byte[] WriteMessage1(ReadOnlySpan<byte> payload)
    {
        if (!_initiator) throw new InvalidOperationException("Ignis: only the initiator writes message 1");
        _ephemeralPrivate ??= X25519.GeneratePrivateKey();
        byte[] ePublic = X25519.PublicKeyFromPrivate(_ephemeralPrivate);
        MixHash(ePublic);
        byte[] body = _cipher.Encrypt(payload, _h); // no key yet: payload passes through
        MixHash(body);
        return [.. ePublic, .. body];
    }

    public byte[] ReadMessage1(byte[] message)
    {
        if (_initiator) throw new InvalidOperationException("Ignis: only the responder reads message 1");
        if (message.Length < 32) throw new CryptographicException("Ignis: message 1 too short");
        _remoteEphemeral = message[..32];
        MixHash(_remoteEphemeral);
        byte[] body = message[32..];
        byte[] payload = _cipher.Decrypt(body, _h);
        MixHash(body);
        return payload;
    }

    // ---- message 2: <- e, ee, s, es ----
    public byte[] WriteMessage2(ReadOnlySpan<byte> payload)
    {
        if (_initiator) throw new InvalidOperationException("Ignis: only the responder writes message 2");
        _ephemeralPrivate ??= X25519.GeneratePrivateKey();
        byte[] ePublic = X25519.PublicKeyFromPrivate(_ephemeralPrivate);
        MixHash(ePublic);
        MixKey(X25519.SharedSecret(_ephemeralPrivate, _remoteEphemeral!));           // ee
        byte[] sPart = _cipher.Encrypt(_staticPublic, _h);                           // s
        MixHash(sPart);
        MixKey(X25519.SharedSecret(_staticPrivate, _remoteEphemeral!));              // es (initiator e × responder s)
        byte[] body = _cipher.Encrypt(payload, _h);
        MixHash(body);
        return [.. ePublic, .. sPart, .. body];
    }

    public byte[] ReadMessage2(byte[] message)
    {
        if (!_initiator) throw new InvalidOperationException("Ignis: only the initiator reads message 2");
        if (message.Length < 32 + 32 + CipherState.TagSize + CipherState.TagSize)
            throw new CryptographicException("Ignis: message 2 too short");
        _remoteEphemeral = message[..32];
        MixHash(_remoteEphemeral);
        MixKey(X25519.SharedSecret(_ephemeralPrivate!, _remoteEphemeral));           // ee
        byte[] sPart = message[32..(32 + 32 + CipherState.TagSize)];
        _remoteStatic = _cipher.Decrypt(sPart, _h);                                 // s
        MixHash(sPart);
        MixKey(X25519.SharedSecret(_ephemeralPrivate!, _remoteStatic));              // es (initiator e × responder s)
        byte[] body = message[(32 + 32 + CipherState.TagSize)..];
        byte[] payload = _cipher.Decrypt(body, _h);
        MixHash(body);
        return payload;
    }

    // ---- message 3: -> s, se, pq ----
    public byte[] WriteMessage3(ReadOnlySpan<byte> payload)
    {
        if (!_initiator) throw new InvalidOperationException("Ignis: only the initiator writes message 3");
        if (_pqRemoteStatic is null) throw new InvalidOperationException("Ignis: peer PQ public key is required");
        byte[] sPart = _cipher.Encrypt(_staticPublic, _h);                           // s
        MixHash(sPart);
        MixKey(X25519.SharedSecret(_staticPrivate, _remoteEphemeral!));              // se
        (byte[] pqSecret, byte[] pqCiphertext) = XWingKeyPair.Encapsulate(_pqRemoteStatic); // pq
        MixKey(pqSecret);
        byte[] body = _cipher.Encrypt(payload, _h);
        MixHash(body);
        return [.. sPart, .. pqCiphertext, .. body];
    }

    public byte[] ReadMessage3(byte[] message)
    {
        if (_initiator) throw new InvalidOperationException("Ignis: only the responder reads message 3");
        int sPartLen = 32 + CipherState.TagSize;
        int pqLen = XWing.CiphertextSize;
        if (message.Length < sPartLen + pqLen + CipherState.TagSize)
            throw new CryptographicException("Ignis: message 3 too short");
        byte[] sPart = message[..sPartLen];
        _remoteStatic = _cipher.Decrypt(sPart, _h);                                  // s
        MixHash(sPart);
        MixKey(X25519.SharedSecret(_ephemeralPrivate!, _remoteStatic));              // se (initiator s × responder e)
        byte[] pqCiphertext = message[sPartLen..(sPartLen + pqLen)];
        byte[] pqSecret = _pqStatic.Decapsulate(pqCiphertext);                       // pq
        MixKey(pqSecret);
        byte[] body = message[(sPartLen + pqLen)..];
        byte[] payload = _cipher.Decrypt(body, _h);
        MixHash(body);
        return payload;
    }

    /// <summary>Splits into (sendingKey, receivingKey) transport keys.</summary>
    public (byte[] sendingKey, byte[] receivingKey) Split()
    {
        (byte[] k1, byte[] k2) = Hkdf.DeriveTwo(_ck, []);
        return _initiator ? (k1, k2) : (k2, k1);
    }

    /// <summary>
    /// REST-ключ Ignis Cloud: HKDF-SHA256(ck, salt="ignis-rest-v1", info="", 32).
    /// ck не мутируется Split(), поэтому доступен и после хендшейка.
    /// </summary>
    public byte[] ExportRestKey()
        => Hkdf.DeriveKey(_ck, 32, System.Text.Encoding.UTF8.GetBytes("ignis-rest-v1"), []);

    public byte[] HandshakeHash => (byte[])_h.Clone();

    // ---- pending state persistence ----
    // Сериализует недоигранный хендшейк (после msg1 или msg2) для локального хранения.
    // Статические ключи стороны не входят: они подставляются при импорте из identity.

    public byte[] ExportPendingState()
    {
        (byte[]? cipherKey, ulong cipherN) = _cipher.Export();
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        w.Write((byte)(_initiator ? 1 : 0));
        w.Write(_h);
        w.Write(_ck);
        w.Write(cipherKey is null ? (byte)0 : (byte)1);
        if (cipherKey is not null) w.Write(cipherKey);
        w.Write(cipherN);
        w.Write(_ephemeralPrivate is null ? (byte)0 : (byte)1);
        if (_ephemeralPrivate is not null) w.Write(_ephemeralPrivate);
        w.Write(_remoteEphemeral is null ? (byte)0 : (byte)1);
        if (_remoteEphemeral is not null) w.Write(_remoteEphemeral);
        w.Write(_remoteStatic is null ? (byte)0 : (byte)1);
        if (_remoteStatic is not null) w.Write(_remoteStatic);
        w.Write(_pqRemoteStatic is null ? (byte)0 : (byte)1);
        if (_pqRemoteStatic is not null) w.Write(_pqRemoteStatic);
        w.Flush();
        return ms.ToArray();
    }

    public static IgnisHandshake ImportPendingState(
        byte[] staticPrivate, XWingKeyPair pqStatic, byte[] blob)
    {
        using MemoryStream ms = new(blob);
        using BinaryReader r = new(ms);
        if (r.ReadByte() != 1) throw new CryptographicException("Ignis: unsupported handshake state version");
        bool initiator = r.ReadByte() == 1;
        IgnisHandshake hs = new(
            initiator,
            staticPrivate,
            X25519.PublicKeyFromPrivate(staticPrivate),
            pqStatic,
            null);
        hs._h = r.ReadBytes(32);
        hs._ck = r.ReadBytes(32);
        if (r.ReadByte() == 1) hs._cipher = CipherState.Import(r.ReadBytes(32), r.ReadUInt64());
        if (r.ReadByte() == 1) hs._ephemeralPrivate = r.ReadBytes(32);
        if (r.ReadByte() == 1) hs._remoteEphemeral = r.ReadBytes(32);
        if (r.ReadByte() == 1) hs._remoteStatic = r.ReadBytes(32);
        if (r.ReadByte() == 1) hs._pqRemoteStatic = r.ReadBytes(XWing.EncapsulationKeySize);
        return hs;
    }
}

/// <summary>Noise CipherState with XChaCha20-Poly1305 and a 64-bit counter nonce.</summary>
public sealed class CipherState
{
    public const int TagSize = 16;

    private byte[]? _key;
    private ulong _n;

    public void InitializeKey(byte[] key)
    {
        _key = key;
        _n = 0;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        if (_key is null) return plaintext.ToArray(); // keyless: MixHash only
        CheckNonce();
        byte[] result = XChaCha20Poly1305.Encrypt(_key, Nonce(_n), plaintext, associatedData);
        _n++;
        return result;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        if (_key is null) return ciphertext.ToArray();
        CheckNonce();
        byte[] result = XChaCha20Poly1305.Decrypt(_key, Nonce(_n), ciphertext, associatedData);
        _n++;
        return result;
    }

    private void CheckNonce()
    {
        if (_key is not null && _n == ulong.MaxValue)
            throw new CryptographicException("Ignis: nonce overflow, session must be rekeyed");
    }

    internal (byte[]? key, ulong n) Export() => (_key is null ? null : (byte[])_key.Clone(), _n);

    internal static CipherState Import(byte[] key, ulong n)
    {
        CipherState state = new();
        state._key = key;
        state._n = n;
        return state;
    }

    private static byte[] Nonce(ulong n)
    {
        byte[] nonce = new byte[XChaCha20Poly1305.NonceSize];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(16), n);
        return nonce;
    }
}
