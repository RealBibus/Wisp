package com.wisp.service;

import com.wisp.crypto.MasterKeyProvider;
import com.wisp.crypto.XChaCha20Poly1305;
import com.wisp.repository.ChatRepository;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.dao.DuplicateKeyException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Service;

import java.nio.charset.StandardCharsets;
import java.util.Base64;
import java.util.List;
import java.util.UUID;

/**
 * Серверная иерархия ключей: MasterKey -> UserKEK -> ChatKey.
 * UserKEK хранится обёрнутым MasterKey, ChatKey каждого чата — обёрнутым
 * UserKEK каждого участника. ChatKey шифрует сообщения чата при хранении.
 */
@Service
public class ChatKeysService {

    private static final Logger log = LoggerFactory.getLogger(ChatKeysService.class);
    private static final String WRAP_PREFIX = "w1:";
    private static final String SEALED_PREFIX = "ign1:";

    private final JdbcTemplate jdbc;
    private final ChatRepository chats;
    private final byte[] masterKey;

    public ChatKeysService(JdbcTemplate jdbc, ChatRepository chats, MasterKeyProvider masterKeyProvider) {
        this.jdbc = jdbc;
        this.chats = chats;
        this.masterKey = masterKeyProvider.masterKey();
    }

    /** UserKEK пользователя: генерируется и оборачивается MasterKey при первом обращении. */
    public byte[] ensureUserKek(UUID userId) {
        byte[] existing = findUserKek(userId);
        if (existing != null) {
            return existing;
        }
        byte[] kek = XChaCha20Poly1305.randomKey32();
        String wrapped = WRAP_PREFIX + Base64.getEncoder().encodeToString(
                XChaCha20Poly1305.seal(masterKey, XChaCha20Poly1305.randomNonce24(), kekId(userId, "kek"), kek));
        if (wrapped == null) {
            throw new IllegalStateException("failed to wrap user kek");
        }
        try {
            jdbc.update("INSERT INTO user_keks (user_id, wrapped_kek, updated_at) VALUES (?, ?, ?)",
                    userId.toString(), wrapped, System.currentTimeMillis());
        } catch (DuplicateKeyException e) {
            // кто-то уже создал ключ — берём его
        }
        byte[] stored = findUserKek(userId);
        if (stored == null) {
            throw new IllegalStateException("user kek unavailable for " + userId);
        }
        return stored;
    }

    /** ChatKey чата: генерируется при первом обращении и оборачивается KEK каждого участника. */
    public byte[] ensureChatKey(UUID chatId) {
        byte[] existing = findChatKey(chatId);
        if (existing != null) {
            return existing;
        }
        List<UUID> members = chats.listMemberIds(chatId);
        if (members.isEmpty()) {
            throw new IllegalStateException("no members for chat " + chatId);
        }
        byte[] chatKey = XChaCha20Poly1305.randomKey32();
        long now = System.currentTimeMillis();
        for (UUID member : members) {
            byte[] kek = ensureUserKek(member);
            String wrapped = WRAP_PREFIX + Base64.getEncoder().encodeToString(
                    XChaCha20Poly1305.seal(kek, XChaCha20Poly1305.randomNonce24(), kekId(chatId, "chat"), chatKey));
            if (wrapped == null) {
                throw new IllegalStateException("failed to wrap chat key");
            }
            try {
                jdbc.update("INSERT INTO chat_keys (chat_id, user_id, wrapped_key, created_at) VALUES (?, ?, ?, ?)",
                        chatId.toString(), member.toString(), wrapped, now);
            } catch (DuplicateKeyException e) {
                // строка уже есть — не трогаем
            }
        }
        byte[] stored = findChatKey(chatId);
        if (stored == null) {
            throw new IllegalStateException("chat key unavailable for " + chatId);
        }
        log.debug("ChatKey создан для чата {}", chatId);
        return stored;
    }

    /** Шифрует текст сообщения при сохранении; формат ign1:base64(nonce||ct||tag). */
    public String seal(UUID chatId, String plaintext) {
        byte[] key = ensureChatKey(chatId);
        byte[] sealed = XChaCha20Poly1305.seal(key, XChaCha20Poly1305.randomNonce24(),
                aad(chatId), plaintext.getBytes(StandardCharsets.UTF_8));
        if (sealed == null) {
            throw new IllegalStateException("failed to seal message for chat " + chatId);
        }
        return SEALED_PREFIX + Base64.getEncoder().encodeToString(sealed);
    }

    /**
     * Расшифровывает текст при чтении. Старые записи (без префикса ign1:)
     * и повреждённые значения возвращаются как есть.
     */
    public String open(UUID chatId, String stored) {
        if (stored == null || !stored.startsWith(SEALED_PREFIX)) {
            return stored;
        }
        byte[] sealed;
        try {
            sealed = Base64.getDecoder().decode(stored.substring(SEALED_PREFIX.length()));
        } catch (IllegalArgumentException e) {
            return stored;
        }
        byte[] key = findChatKey(chatId);
        if (key == null) {
            return stored;
        }
        byte[] plain = XChaCha20Poly1305.open(key, sealed, aad(chatId));
        if (plain == null) {
            return stored;
        }
        return new String(plain, StandardCharsets.UTF_8);
    }

    /**
     * Шифрует бинарный блоб (медиа, голосовые) ChatKey'ом чата.
     * AAD = "media:<chatId>", чтобы блоб нельзя было переместить между чатами.
     */
    public byte[] sealBytes(UUID chatId, byte[] plaintext) {
        byte[] key = ensureChatKey(chatId);
        byte[] sealed = XChaCha20Poly1305.seal(key, XChaCha20Poly1305.randomNonce24(),
                mediaAad(chatId), plaintext);
        if (sealed == null) {
            throw new IllegalStateException("failed to seal media for chat " + chatId);
        }
        return sealed;
    }

    /** Расшифровывает бинарный блоб; null при отсутствии ключа или повреждённых данных. */
    public byte[] openBytes(UUID chatId, byte[] sealed) {
        byte[] key = findChatKey(chatId);
        if (key == null) {
            return null;
        }
        return XChaCha20Poly1305.open(key, sealed, mediaAad(chatId));
    }

    private byte[] findUserKek(UUID userId) {
        List<String> rows = jdbc.queryForList(
                "SELECT wrapped_kek FROM user_keks WHERE user_id = ?",
                String.class, userId.toString());
        if (rows.isEmpty()) {
            return null;
        }
        return unwrap(rows.get(0), masterKey, kekId(userId, "kek"));
    }

    private byte[] findChatKey(UUID chatId) {
        List<String> rows = jdbc.queryForList(
                "SELECT wrapped_key FROM chat_keys WHERE chat_id = ? LIMIT 1",
                String.class, chatId.toString());
        if (rows.isEmpty()) {
            return null;
        }
        // MasterKey -> UserKEK владельца строки -> ChatKey
        String owner = jdbc.queryForObject(
                "SELECT user_id FROM chat_keys WHERE chat_id = ? LIMIT 1",
                String.class, chatId.toString());
        if (owner == null) {
            return null;
        }
        byte[] kek = ensureUserKek(UUID.fromString(owner));
        return unwrap(rows.get(0), kek, kekId(chatId, "chat"));
    }

    private static byte[] unwrap(String wrapped, byte[] wrappingKey, byte[] aad) {
        if (wrapped == null || !wrapped.startsWith(WRAP_PREFIX)) {
            return null;
        }
        try {
            byte[] blob = Base64.getDecoder().decode(wrapped.substring(WRAP_PREFIX.length()));
            return XChaCha20Poly1305.open(wrappingKey, blob, aad);
        } catch (IllegalArgumentException e) {
            return null;
        }
    }

    private static byte[] aad(UUID chatId) {
        return chatId.toString().getBytes(StandardCharsets.US_ASCII);
    }

    private static byte[] mediaAad(UUID chatId) {
        return ("media:" + chatId).getBytes(StandardCharsets.US_ASCII);
    }

    private static byte[] kekId(UUID id, String role) {
        return (role + ":" + id).getBytes(StandardCharsets.US_ASCII);
    }
}
