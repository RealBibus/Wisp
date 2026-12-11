using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wisp.Ignis;
using Wisp.Models;

namespace Wisp.Services;

/// <summary>
/// Клиентская часть протокола Ignis: identity (X25519 + XWing), публикация бандла,
/// Noise XX хендшейк между пользователями и Double Ratchet для текстов direct-чатов.
/// Сервер видит только непрозрачные конверты.
/// </summary>
public sealed class IgnisService
{
    public const string Algorithm = "ignis-v1";
    private const byte StageHandshake1 = 0x01;
    private const byte StageHandshake2 = 0x02;
    private const byte StageHandshake3 = 0x03;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wisp");

    private byte[]? _staticPrivate;
    private XWingKeyPair? _pq;
    private string? _selfId;
    private ApiClient? _api;

    private readonly Dictionary<string, PeerSession> _sessions = new(StringComparer.Ordinal);

    // Расшифрованные тексты (chatId -> messageId -> plaintext): нужна и для истории,
    // и для своих отправленных сообщений, которые ratchet повторно не расшифровывает.
    private readonly Dictionary<string, Dictionary<string, string>> _plaintextCache = new(StringComparer.Ordinal);
    private bool _cacheDirty;

    private sealed class PeerSession
    {
        public string State = "idle"; // idle | initiator | responder | active
        public IgnisHandshake? Handshake;
        public DoubleRatchet? Ratchet;
        public List<string> PendingOutgoing = new();
        public bool InsistInitiator; // победил в гонке двух одновременных хендшейков
        public byte[]? PeerIdentityPublic; // X25519 identity peer'а — для safety number
    }

    /// <summary>
    /// Safety number сессии с peer'ом: SHA3-256 от identity-ключей обоих участников
    /// (отсортированы, порядок одинаков у обоих). Совпадает у обоих — канал не перехвачен.
    /// </summary>
    public string? GetSafetyNumber(string peerId)
    {
        if (string.IsNullOrEmpty(peerId) || _staticPrivate is null) return null;
        PeerSession session = GetSession(peerId);
        if (session.State != "active" || session.Ratchet is null || session.PeerIdentityPublic is null)
            return null;
        try
        {
            byte[] mine = X25519.PublicKeyFromPrivate(_staticPrivate);
            byte[] theirs = (byte[])session.PeerIdentityPublic.Clone();
            int cmp = 0;
            for (int i = 0; i < Math.Min(mine.Length, theirs.Length) && cmp == 0; i++)
                cmp = mine[i].CompareTo(theirs[i]);
            if (cmp == 0) cmp = mine.Length.CompareTo(theirs.Length);
            byte[] first = cmp <= 0 ? mine : theirs;
            byte[] second = cmp <= 0 ? theirs : mine;

            using MemoryStream ms = new();
            ms.Write(BitConverter.GetBytes(first.Length));
            ms.Write(first);
            ms.Write(BitConverter.GetBytes(second.Length));
            ms.Write(second);
            byte[] hash = Sha3_256.Hash(ms.ToArray());

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 6; i++)
            {
                if (i > 0) sb.Append(' ');
                int group = (hash[2 * i] << 8) | hash[2 * i + 1];
                sb.Append((group % 100000).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(5, '0'));
            }
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    public bool IsEnabled(ChatSummary chat)
        => string.Equals(chat.Kind, "secret", StringComparison.Ordinal)
           && !string.IsNullOrEmpty(chat.PeerUserId);

    // ---- identity ----

    /// <summary>Загружает или создаёт identity и публикует бандл на сервере.</summary>
    public async Task InitializeAsync(ApiClient api, string selfId)
    {
        _api = api;
        _selfId = selfId;
        LoadIdentity();
        if (_staticPrivate is null || _pq is null)
        {
            _staticPrivate = X25519.GeneratePrivateKey();
            _pq = XWingKeyPair.Generate();
            SaveIdentity();
        }

        try
        {
            await api.PutIgnisIdentityAsync(
                Convert.ToBase64String(X25519.PublicKeyFromPrivate(_staticPrivate)),
                Convert.ToBase64String(_pq.PublicKey));
        }
        catch (Exception)
        {
            // Бандл опубликуем при следующем запуске, если сервер недоступен.
        }
    }

    private void LoadIdentity()
    {
        try
        {
            string path = Path.Combine(_folder, "ignis-identity.dat");
            if (!File.Exists(path)) return;
            byte[] raw = File.ReadAllBytes(path);
            byte[] plain = Unprotect(raw);
            IdentityBlob? blob = JsonSerializer.Deserialize<IdentityBlob>(plain, JsonOptions);
            if (blob?.X25519Private is null || blob.XwingPrivate is null) return;
            _staticPrivate = Convert.FromBase64String(blob.X25519Private);
            _pq = XWingKeyPair.Import(Convert.FromBase64String(blob.XwingPrivate));
        }
        catch
        {
            _staticPrivate = null;
            _pq = null;
        }
    }

    private void SaveIdentity()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            IdentityBlob blob = new(
                Convert.ToBase64String(_staticPrivate!),
                Convert.ToBase64String(_pq!.DecapsulationKey));
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(blob, JsonOptions);
            File.WriteAllBytes(Path.Combine(_folder, "ignis-identity.dat"), Protect(plain));
        }
        catch
        {
        }
    }

    private sealed record IdentityBlob(string X25519Private, string XwingPrivate);

    private static byte[] Protect(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
            return System.Security.Cryptography.ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        return plain;
    }

    private static byte[] Unprotect(byte[] stored)
    {
        if (OperatingSystem.IsWindows())
            return System.Security.Cryptography.ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
        return stored;
    }

    // ---- outgoing ----

    public sealed record Outgoing(string Text, string Algorithm, string Kind);

    /// <summary>
    /// Готовит отправку текста в direct-чат. Возвращает одно готовое сообщение
    /// (шифртекст или открытый fallback) — либо null, если отправка отложена
    /// до завершения хендшейка (текст ляжет в очередь сессии).
    /// </summary>
    public async Task<Outgoing?> PrepareSendAsync(ChatSummary chat, string plaintext, CancellationToken ct)
    {
        if (!IsEnabled(chat)) return new Outgoing(plaintext, "plain", "text");
        string peerId = chat.PeerUserId!;

        PeerSession session = GetSession(peerId);
        if (session.State == "active" && session.Ratchet is not null)
        {
            byte[] envelope = session.Ratchet.Encrypt(Encoding.UTF8.GetBytes(plaintext));
            SaveSessions();
            return new Outgoing(Convert.ToBase64String(envelope), Algorithm, "text");
        }

        if (session.State == "initiator")
        {
            session.PendingOutgoing.Add(plaintext);
            SaveSessions();
            return null; // ждём msg2 от peer'а
        }

        // Новая сессия (или отвечаем на их msg1 — State == responder: просто ждём m3).
        if (session.State == "responder")
        {
            session.PendingOutgoing.Add(plaintext);
            SaveSessions();
            return null;
        }

        byte[]? peerX25519 = null;
        byte[]? peerXwing = null;
        try
        {
            IgnisIdentity bundle = await _api!.GetIgnisIdentityAsync(peerId, ct);
            peerX25519 = Convert.FromBase64String(bundle.X25519);
            peerXwing = Convert.FromBase64String(bundle.Xwing);
        }
        catch
        {
            // У peer'а нет Ignis-бандла (старый клиент) — отправляем открыто.
            return new Outgoing(plaintext, "plain", "text");
        }

        try
        {
            IgnisHandshake hs = IgnisHandshake.CreateInitiator(_staticPrivate!, peerX25519, _pq!, peerXwing);
            byte[] m1 = hs.WriteMessage1([]);
            session.Handshake = hs;
            session.State = "initiator";
            session.InsistInitiator = string.CompareOrdinal(_selfId, peerId) < 0;
            session.PeerIdentityPublic = peerX25519;
            session.PendingOutgoing.Add(plaintext);
            SaveSessions();
            await _api!.SendMessageAsync(chat.Id, Convert.ToBase64String(Pack(StageHandshake1, m1)), null, Algorithm, "ignis", ct: ct);
            return null; // текст уйдёт после msg3
        }
        catch
        {
            session.State = "idle";
            return new Outgoing(plaintext, "plain", "text");
        }
    }

    // ---- incoming ----

    /// <summary>
    /// Пропускает батч сообщений истории через состояние Ignis: обрабатывает хендшейки,
    /// расшифровывает тексты, скрывает служебные сообщения. Порядок важен.
    /// </summary>
    public async Task<IReadOnlyList<ChatMessage>> ProcessIncomingAsync(
        string chatId, string? peerId, IReadOnlyList<ChatMessage> items, bool allowHandshake = true)
    {
        List<ChatMessage> result = new(items.Count);
        List<ChatMessage> deferred = new();
        bool changed = false;

        foreach (ChatMessage message in items)
        {
            bool isIgnis = string.Equals(message.Algorithm, Algorithm, StringComparison.Ordinal);
            if (!isIgnis)
            {
                result.Add(message);
                continue;
            }

            if (string.Equals(message.Kind, "ignis", StringComparison.Ordinal))
            {
                if (allowHandshake)
                {
                    changed = true;
                    await HandleHandshakeAsync(chatId, peerId, message);
                }
                continue;
            }

            if (message.Sender.Id == _selfId)
            {
                // Своё отправленное: plaintext берём из кэша.
                if (TryCacheGet(chatId, message.Id, out string? cached))
                    result.Add(message with { Text = cached });
                else
                    result.Add(Incompatible(message));
                continue;
            }

            if (TryCacheGet(chatId, message.Id, out string? known))
            {
                result.Add(message with { Text = known });
                continue;
            }

            if (peerId is not null && TryDecrypt(chatId, peerId, message, out string? plaintext))
            {
                result.Add(message with { Text = plaintext });
                continue;
            }

            deferred.Add(message);
        }

        // Сообщения, пришедшие раньше завершения хендшейка: пробуем ещё раз после него.
        foreach (ChatMessage message in deferred)
        {
            if (peerId is not null && TryDecrypt(chatId, peerId, message, out string? plaintext))
                result.Add(message with { Text = plaintext });
            else
                result.Add(Incompatible(message));
        }

        if (changed || _cacheDirty) SaveSessions();
        return result;
    }

    /// <summary>Расшифровка одиночного сообщения (для превью в уведомлениях).</summary>
    public bool TryPreview(ChatSummary? chat, ChatMessage message, out string plaintext)
    {
        plaintext = string.Empty;
        if (chat is null || !IsEnabled(chat)) { plaintext = message.Text; return true; }
        if (!string.Equals(message.Algorithm, Algorithm, StringComparison.Ordinal)) { plaintext = message.Text; return true; }
        if (string.Equals(message.Kind, "ignis", StringComparison.Ordinal)) return false;
        if (TryCacheGet(chat.Id, message.Id, out string? cached)) { plaintext = cached; return true; }
        if (chat.PeerUserId is not null && TryDecrypt(chat.Id, chat.PeerUserId, message, out string? text))
        {
            plaintext = text;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Шифрует текст готовой сессией (для редактирования сообщения).
    /// null — сессия ещё не установлена.
    /// </summary>
    public string? EncryptDirect(ChatSummary chat, string plaintext)
    {
        if (!IsEnabled(chat)) return plaintext;
        PeerSession session = GetSession(chat.PeerUserId!);
        if (session.State != "active" || session.Ratchet is null) return null;
        byte[] envelope = session.Ratchet.Encrypt(Encoding.UTF8.GetBytes(plaintext));
        SaveSessions();
        return Convert.ToBase64String(envelope);
    }

    // ---- E2E сигналинг звонков (любой direct-чат, где есть активная сессия с peer'ом) ----

    public bool HasActiveSession(string? peerId)
        => !string.IsNullOrEmpty(peerId) && GetSession(peerId).State == "active";

    /// <summary>Шифрует произвольный текст (сигналинг звонка) ratchet-сессией с peer'ом; null — сессии нет.</summary>
    public string? EncryptForPeer(string peerId, string plaintext)
    {
        PeerSession session = GetSession(peerId);
        if (session.State != "active" || session.Ratchet is null) return null;
        byte[] envelope = session.Ratchet.Encrypt(Encoding.UTF8.GetBytes(plaintext));
        SaveSessions();
        return Convert.ToBase64String(envelope);
    }

    /// <summary>Расшифровывает ratchet-конверт от peer'а; null — нет сессии или повреждено.</summary>
    public string? DecryptForPeer(string peerId, string envelopeBase64)
    {
        PeerSession session = GetSession(peerId);
        if (session.State != "active" || session.Ratchet is null) return null;
        byte[] raw;
        try { raw = Convert.FromBase64String(envelopeBase64); }
        catch { return null; }
        byte[] plain;
        try { plain = session.Ratchet.Decrypt(raw); }
        catch { return null; }
        return Encoding.UTF8.GetString(plain);
    }

    private static ChatMessage Incompatible(ChatMessage message)
        => message with { Text = "\u0001IGNIS-UNREADABLE" };

    // ---- handshake handling ----

    private async Task HandleHandshakeAsync(string chatId, string? peerId, ChatMessage message)
    {
        if (peerId is null || _staticPrivate is null || _pq is null) return;
        byte[] raw;
        try { raw = Convert.FromBase64String(message.Text); }
        catch { return; }
        if (raw.Length < 2) return;
        byte stage = raw[0];
        byte[] payload = raw[1..];

        PeerSession session = GetSession(peerId);
        try
        {
            switch (stage)
            {
                case StageHandshake1:
                {
                    if (session.State == "initiator" && session.InsistInitiator)
                        return; // гонка: наш хендшейк первичен, их msg1 игнорируем
                    IgnisHandshake hs = IgnisHandshake.CreateResponder(_staticPrivate, _pq);
                    hs.ReadMessage1(payload);
                    byte[] m2 = hs.WriteMessage2([]);
                    session.Handshake = hs;
                    session.State = "responder";
                    session.InsistInitiator = string.CompareOrdinal(_selfId, peerId) < 0;
                    try { session.PeerIdentityPublic = hs.RemoteStaticKey; } catch { }
                    SaveSessions();
                    await _api!.SendMessageAsync(chatId, Convert.ToBase64String(Pack(StageHandshake2, m2)), null, Algorithm, "ignis", ct: default);
                    break;
                }
                case StageHandshake2:
                {
                    if (session.State != "initiator" || session.Handshake is null) return;
                    session.Handshake.ReadMessage2(payload);
                    // ratchet-ключ инициатора едет в payload msg3
                    byte[] ratchetPriv = X25519.GeneratePrivateKey();
                    byte[] ratchetPub = X25519.PublicKeyFromPrivate(ratchetPriv);
                    byte[] m3 = session.Handshake.WriteMessage3(ratchetPub);
                    byte[] rootKey = RootKeyFrom(session.Handshake);
                    byte[] remoteStatic = session.Handshake.RemoteStaticKey;
                    session.Ratchet = DoubleRatchet.InitSender(rootKey, ratchetPriv, remoteStatic);
                    session.State = "active";
                    session.Handshake = null;
                    SaveSessions();
                    await _api!.SendMessageAsync(chatId, Convert.ToBase64String(Pack(StageHandshake3, m3)), null, Algorithm, "ignis", ct: default);
                    await FlushPendingAsync(chatId, session);
                    break;
                }
                case StageHandshake3:
                {
                    if (session.State != "responder" || session.Handshake is null) return;
                    if (payload.Length != 32) return;
                    session.Handshake.ReadMessage3(payload);
                    byte[] rootKey = RootKeyFrom(session.Handshake);
                    session.Ratchet = DoubleRatchet.InitResponder(rootKey, _staticPrivate, payload);
                    session.State = "active";
                    session.Handshake = null;
                    SaveSessions();
                    await FlushPendingAsync(chatId, session);
                    break;
                }
            }
        }
        catch
        {
            // Повреждённый хендшейк не роняет обработку истории.
        }
    }

    private static byte[] RootKeyFrom(IgnisHandshake handshake)
        => Hkdf.DeriveKey(handshake.HandshakeHash, 32, [], "IgnisRoot"u8.ToArray());

    private async Task FlushPendingAsync(string chatId, PeerSession session)
    {
        if (session.Ratchet is null || session.PendingOutgoing.Count == 0) return;
        List<string> queue = new(session.PendingOutgoing);
        session.PendingOutgoing.Clear();
        foreach (string plaintext in queue)
        {
            byte[] envelope = session.Ratchet.Encrypt(Encoding.UTF8.GetBytes(plaintext));
            try
            {
                ChatMessage sent = await _api!.SendMessageAsync(chatId, Convert.ToBase64String(envelope), null, Algorithm, "text");
                if (_selfId is not null) CachePut(chatId, sent.Id, plaintext);
            }
            catch
            {
                session.PendingOutgoing.Add(plaintext); // вернём в очередь при ошибке
                break;
            }
        }
        SaveSessions();
    }

    // ---- ratchet ----

    private bool TryDecrypt(string chatId, string peerId, ChatMessage message, out string plaintext)
    {
        plaintext = string.Empty;
        PeerSession session = GetSession(peerId);
        if (session.Ratchet is null) return false;
        byte[] envelope;
        try { envelope = Convert.FromBase64String(message.Text); }
        catch { return false; }
        try
        {
            byte[] data = session.Ratchet.Decrypt(envelope);
            plaintext = Encoding.UTF8.GetString(data);
            CachePut(chatId, message.Id, plaintext);
            SaveSessions();
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---- cache & persistence ----

    private PeerSession GetSession(string peerId)
    {
        if (_sessions.TryGetValue(peerId, out PeerSession? session)) return session;
        session = new PeerSession();
        _sessions[peerId] = session;
        return session;
    }

    private bool TryCacheGet(string chatId, string messageId, out string plaintext)
    {
        plaintext = string.Empty;
        if (_plaintextCache.TryGetValue(chatId, out Dictionary<string, string>? byId)
            && byId.TryGetValue(messageId, out string? value))
        {
            plaintext = value;
            return true;
        }
        return false;
    }

    private void CachePut(string chatId, string messageId, string plaintext)
    {
        if (!_plaintextCache.TryGetValue(chatId, out Dictionary<string, string>? byId))
        {
            byId = new Dictionary<string, string>(StringComparer.Ordinal);
            _plaintextCache[chatId] = byId;
        }
        if (byId.TryGetValue(messageId, out string? old) && old == plaintext) return;
        byId[messageId] = plaintext;
        _cacheDirty = true;
        TrimCache();
    }

    private void TrimCache()
    {
        const int MaxChats = 50;
        const int MaxPerChat = 400;
        while (_plaintextCache.Count > MaxChats)
            _plaintextCache.Remove(_plaintextCache.Keys.First());
        foreach (Dictionary<string, string> byId in _plaintextCache.Values)
        {
            while (byId.Count > MaxPerChat)
                byId.Remove(byId.Keys.First());
        }
    }

    /// <summary>Запоминает открытый текст своего отправленного Ignis-сообщения.</summary>
    public void RememberSent(string chatId, string messageId, string plaintext)
    {
        CachePut(chatId, messageId, plaintext);
        SaveSessions();
    }

    private sealed record SessionBlob(
        string PeerId,
        string State,
        bool InsistInitiator,
        string? HandshakeState,
        string? RatchetState,
        List<string> PendingOutgoing);

    private sealed record StoreBlob(
        List<SessionBlob> Sessions,
        Dictionary<string, Dictionary<string, string>> Cache);

    public void SaveSessions()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            List<SessionBlob> sessions = new();
            foreach ((string peerId, PeerSession session) in _sessions)
            {
                if (session.State == "idle") continue;
                sessions.Add(new SessionBlob(
                    peerId,
                    session.State,
                    session.InsistInitiator,
                    session.Handshake is null ? null : Convert.ToBase64String(session.Handshake.ExportPendingState()),
                    session.Ratchet is null ? null : Convert.ToBase64String(session.Ratchet.ExportState()),
                    new List<string>(session.PendingOutgoing)));
            }
            StoreBlob blob = new(sessions, _plaintextCache);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(blob, JsonOptions);
            File.WriteAllBytes(Path.Combine(_folder, "ignis-sessions.dat"), Protect(plain));
            _cacheDirty = false;
        }
        catch
        {
        }
    }

    public void LoadSessions()
    {
        try
        {
            string path = Path.Combine(_folder, "ignis-sessions.dat");
            if (!File.Exists(path)) return;
            byte[] plain = Unprotect(File.ReadAllBytes(path));
            StoreBlob? blob = JsonSerializer.Deserialize<StoreBlob>(plain, JsonOptions);
            if (blob is null) return;
            _plaintextCache.Clear();
            foreach ((string chatId, Dictionary<string, string> byId) in blob.Cache)
                _plaintextCache[chatId] = new Dictionary<string, string>(byId, StringComparer.Ordinal);
            _sessions.Clear();
            foreach (SessionBlob s in blob.Sessions)
            {
                PeerSession session = new()
                {
                    State = s.State,
                    InsistInitiator = s.InsistInitiator,
                    PendingOutgoing = new List<string>(s.PendingOutgoing),
                };
                if (_staticPrivate is not null && _pq is not null && s.HandshakeState is not null)
                {
                    try
                    {
                        session.Handshake = IgnisHandshake.ImportPendingState(
                            _staticPrivate, _pq, Convert.FromBase64String(s.HandshakeState));
                    }
                    catch { }
                }
                if (s.RatchetState is not null)
                {
                    try { session.Ratchet = DoubleRatchet.ImportState(Convert.FromBase64String(s.RatchetState)); }
                    catch { }
                }
                if (session.State == "active" && session.Ratchet is null) session.State = "idle";
                _sessions[s.PeerId] = session;
            }
        }
        catch
        {
        }
    }

    private static byte[] Pack(byte stage, byte[] payload)
    {
        byte[] result = new byte[1 + payload.Length];
        result[0] = stage;
        payload.CopyTo(result, 1);
        return result;
    }
}
