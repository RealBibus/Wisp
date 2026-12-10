using System.Security.Cryptography;

namespace Wisp.Ignis;

/// <summary>
/// Double Ratchet (Signal spec) over X25519 + XChaCha20-Poly1305 with HKDF-SHA256.
/// Envelope format: header (32-byte sender ratchet key + PN + N) || ciphertext.
/// The header authenticates as AEAD associated data.
/// </summary>
public sealed class DoubleRatchet
{
    public const int HeaderSize = 32 + 4 + 8;
    private const int MaxSkip = 512;

    private byte[] _rootKey;
    private byte[]? _chainKeySend;
    private byte[]? _chainKeyRecv;
    private byte[] _dhPrivate;
    private byte[] _dhPublic;
    private byte[]? _dhRemote;
    private ulong _sendCount;
    private ulong _recvCount;
    private uint _prevSendCount;
    private readonly Dictionary<string, byte[]> _skipped = new();

    private DoubleRatchet(byte[] rootKey, byte[] dhPrivate, byte[] dhPublic, byte[]? dhRemote)
    {
        _rootKey = rootKey;
        _dhPrivate = dhPrivate;
        _dhPublic = dhPublic;
        _dhRemote = dhRemote;
    }

    /// <summary>Init for the session initiator: derives the first sending chain immediately.</summary>
    public static DoubleRatchet InitSender(byte[] rootKey, byte[] dhPrivate, byte[] remoteDhPublic)
    {
        DoubleRatchet ratchet = new(rootKey, dhPrivate, X25519.PublicKeyFromPrivate(dhPrivate), remoteDhPublic);
        (ratchet._rootKey, ratchet._chainKeySend) = KdfRoot(ratchet._rootKey, X25519.SharedSecret(dhPrivate, remoteDhPublic));
        return ratchet;
    }

    /// <summary>Init for the session responder: the first receiving header triggers the DH ratchet.</summary>
    public static DoubleRatchet InitReceiver(byte[] rootKey, byte[] dhPrivate)
        => new(rootKey, dhPrivate, X25519.PublicKeyFromPrivate(dhPrivate), null);

    /// <summary>
    /// Init for the session responder that already knows the initiator's ratchet public key
    /// (delivered in handshake message 3): both chains are derived immediately, so the responder
    /// can send first.
    /// </summary>
    public static DoubleRatchet InitResponder(byte[] rootKey, byte[] dhPrivate, byte[] remoteDhPublic)
    {
        DoubleRatchet ratchet = new(rootKey, dhPrivate, X25519.PublicKeyFromPrivate(dhPrivate), null);
        ratchet.DhratchetStep(remoteDhPublic);
        return ratchet;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        if (_chainKeySend is null)
            throw new InvalidOperationException("Ignis: sending chain is not ready yet");
        (byte[] messageKey, _chainKeySend) = KdfChain(_chainKeySend);
        byte[] header = BuildHeader(_dhPublic, _prevSendCount, _sendCount);
        byte[] ciphertext = XChaCha20Poly1305.Encrypt(messageKey, Nonce(_sendCount), plaintext, header);
        _sendCount++;
        return [.. header, .. ciphertext];
    }

    public byte[] Decrypt(byte[] envelope)
    {
        if (envelope.Length < HeaderSize + XChaCha20Poly1305.TagSize)
            throw new CryptographicException("Ignis: envelope too short");
        byte[] header = envelope[..HeaderSize];
        byte[] ciphertext = envelope[HeaderSize..];

        (byte[] headerDh, uint headerPn, ulong headerN) = ParseHeader(header);

        // Skipped messages from the current receiving chain.
        if (_dhRemote is not null && headerDh.SequenceEqual(_dhRemote) && headerN > _recvCount)
        {
            byte[]? skippedKey = TakeSkipped(headerDh, headerN);
            if (skippedKey is null) SkipMessages(headerN);
        }
        else if (_dhRemote is null || !headerDh.SequenceEqual(_dhRemote))
        {
            // Skipped messages from the previous chain, then a DH ratchet step.
            SkipPreviousChain(headerPn);
            DhratchetStep(headerDh);
        }

        if (_chainKeyRecv is null)
            throw new CryptographicException("Ignis: receiving chain is not ready");

        byte[]? messageKey = TakeSkipped(headerDh, headerN);
        if (messageKey is null)
        {
            if (headerN < _recvCount)
                throw new CryptographicException("Ignis: message replayed");
            SkipMessages(headerN);
            (messageKey, _chainKeyRecv) = KdfChain(_chainKeyRecv);
            _recvCount++;
        }

        return XChaCha20Poly1305.Decrypt(messageKey, Nonce(headerN), ciphertext, header);
    }

    private void SkipMessages(ulong until)
    {
        if (_chainKeyRecv is null) return;
        if (_recvCount + MaxSkip < until)
            throw new CryptographicException("Ignis: too many skipped messages");
        while (_recvCount < until)
        {
            (byte[] messageKey, _chainKeyRecv) = KdfChain(_chainKeyRecv);
            _skipped[SkippedKey(_dhRemote!, _recvCount)] = messageKey;
            _recvCount++;
        }
    }

    private void SkipPreviousChain(uint until)
    {
        if (_chainKeyRecv is null || _dhRemote is null) return;
        if (_recvCount + MaxSkip < until)
            throw new CryptographicException("Ignis: too many skipped messages");
        while (_recvCount < until)
        {
            (byte[] messageKey, _chainKeyRecv) = KdfChain(_chainKeyRecv);
            _skipped[SkippedKey(_dhRemote, _recvCount)] = messageKey;
            _recvCount++;
        }
    }

    private void DhratchetStep(byte[] remoteDhPublic)
    {
        _prevSendCount = (uint)_sendCount;
        _sendCount = 0;
        _recvCount = 0;
        _dhRemote = remoteDhPublic;
        (_rootKey, _chainKeyRecv) = KdfRoot(_rootKey, X25519.SharedSecret(_dhPrivate, remoteDhPublic));
        _dhPrivate = X25519.GeneratePrivateKey();
        _dhPublic = X25519.PublicKeyFromPrivate(_dhPrivate);
        (_rootKey, _chainKeySend) = KdfRoot(_rootKey, X25519.SharedSecret(_dhPrivate, remoteDhPublic));
    }

    private byte[]? TakeSkipped(byte[] dh, ulong n)
    {
        string key = SkippedKey(dh, n);
        if (!_skipped.TryGetValue(key, out byte[]? messageKey)) return null;
        _skipped.Remove(key);
        return messageKey;
    }

    private static string SkippedKey(byte[] dh, ulong n) => Convert.ToHexString(dh) + ":" + n;

    private static byte[] BuildHeader(byte[] dhPublic, uint prevCount, ulong count)
    {
        byte[] header = new byte[HeaderSize];
        dhPublic.CopyTo(header, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), prevCount);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(36), count);
        return header;
    }

    private static (byte[] dh, uint pn, ulong n) ParseHeader(byte[] header)
    {
        byte[] dh = header[..32].ToArray();
        uint pn = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32));
        ulong n = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(36));
        return (dh, pn, n);
    }

    /// <summary>KDF_RK: new root key + chain key from the DH output.</summary>
    private static (byte[] rootKey, byte[] chainKey) KdfRoot(byte[] rootKey, byte[] dhOut)
    {
        byte[] okm = Hkdf.DeriveKey(dhOut, 64, rootKey, "IgnisRatchet"u8.ToArray());
        return (okm[..32], okm[32..]);
    }

    /// <summary>KDF_CK: message key + advanced chain key (HMAC-SHA256, per Signal spec).</summary>
    private static (byte[] messageKey, byte[] chainKey) KdfChain(byte[] chainKey)
    {
        using HMACSHA256 hmac = new(chainKey);
        byte[] messageKey = hmac.ComputeHash([0x01]);
        byte[] nextChain = hmac.ComputeHash([0x02]);
        return (messageKey, nextChain);
    }

    private static byte[] Nonce(ulong n)
    {
        byte[] nonce = new byte[XChaCha20Poly1305.NonceSize];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(16), n);
        return nonce;
    }

    // ---- state persistence ----

    /// <summary>Serializes the full ratchet state for local storage (not a secret container).</summary>
    public byte[] ExportState()
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        w.Write(_rootKey);
        w.Write(_chainKeySend is null ? (byte)0 : (byte)1);
        if (_chainKeySend is not null) w.Write(_chainKeySend);
        w.Write(_chainKeyRecv is null ? (byte)0 : (byte)1);
        if (_chainKeyRecv is not null) w.Write(_chainKeyRecv);
        w.Write(_dhPrivate);
        w.Write(_dhPublic);
        w.Write(_dhRemote is null ? (byte)0 : (byte)1);
        if (_dhRemote is not null) w.Write(_dhRemote);
        w.Write(_sendCount);
        w.Write(_recvCount);
        w.Write(_prevSendCount);
        w.Write(_skipped.Count);
        foreach ((string key, byte[] messageKey) in _skipped)
        {
            int sep = key.IndexOf(':');
            byte[] dh = Convert.FromHexString(key[..sep]);
            ulong n = ulong.Parse(key[(sep + 1)..]);
            w.Write(dh);
            w.Write(n);
            w.Write(messageKey);
        }
        w.Flush();
        return ms.ToArray();
    }

    public static DoubleRatchet ImportState(byte[] blob)
    {
        using MemoryStream ms = new(blob);
        using BinaryReader r = new(ms);
        if (r.ReadByte() != 1) throw new CryptographicException("Ignis: unsupported ratchet state version");
        DoubleRatchet ratchet = new(
            r.ReadBytes(32),
            r.ReadBytes(32),
            r.ReadBytes(32),
            null);
        if (r.ReadByte() == 1) ratchet._chainKeySend = r.ReadBytes(32);
        if (r.ReadByte() == 1) ratchet._chainKeyRecv = r.ReadBytes(32);
        if (r.ReadByte() == 1) ratchet._dhRemote = r.ReadBytes(32);
        ratchet._sendCount = r.ReadUInt64();
        ratchet._recvCount = r.ReadUInt64();
        ratchet._prevSendCount = r.ReadUInt32();
        int skipped = r.ReadInt32();
        for (int i = 0; i < skipped; i++)
        {
            byte[] dh = r.ReadBytes(32);
            ulong n = r.ReadUInt64();
            byte[] messageKey = r.ReadBytes(32);
            ratchet._skipped[SkippedKey(dh, n)] = messageKey;
        }
        return ratchet;
    }
}
