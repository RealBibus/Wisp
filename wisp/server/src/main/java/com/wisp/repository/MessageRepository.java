package com.wisp.repository;

import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.stereotype.Repository;

import java.time.Instant;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;





@Repository
public class MessageRepository {

    public record EncryptedMessage(
            UUID id,
            UUID chatId,
            UUID senderId,
            String senderUsername,
            String senderNickname,
            String senderAvatarPath,
            String senderAvatarUrl,
            String ciphertext,
            String nonce,
            String mac,
            String algorithm,
            String kind,
            Instant createdAt,
            UUID replyToId,
            String replyCiphertext,
            String replyNonce,
            String replyMac,
            String replyAlgorithm,
            String replyKind,
            String replySenderNickname,
            Instant editedAt,
            String forwardedFromSenderNickname,
            String forwardedFromText
    ) {
    }

    private static final RowMapper<EncryptedMessage> MESSAGE_MAPPER = (rs, rowNum) -> {
        String replyTo = rs.getString("reply_to_id");
        String kind = rs.getString("kind");
        long editedAtRaw = rs.getLong("edited_at");
        Instant editedAt = rs.wasNull() ? null : Instant.ofEpochMilli(editedAtRaw);
        return new EncryptedMessage(
                UUID.fromString(rs.getString("id")),
                UUID.fromString(rs.getString("chat_id")),
                UUID.fromString(rs.getString("sender_id")),
                rs.getString("sender_username"),
                rs.getString("sender_nickname"),
                rs.getString("sender_avatar_path"),
                rs.getString("sender_avatar_url"),
                rs.getString("ciphertext"),
                rs.getString("nonce"),
                rs.getString("mac"),
                rs.getString("algorithm"),
                kind == null || kind.isBlank() ? "text" : kind,
                Instant.ofEpochMilli(rs.getLong("created_at")),
                replyTo == null || replyTo.isBlank() ? null : UUID.fromString(replyTo),
                rs.getString("reply_ciphertext"),
                rs.getString("reply_nonce"),
                rs.getString("reply_mac"),
                rs.getString("reply_algorithm"),
                rs.getString("reply_kind"),
                rs.getString("reply_sender_nickname"),
                editedAt,
                rs.getString("forwarded_from_sender_nickname"),
                rs.getString("forwarded_from_text")
        );
    };

    private static final String SELECT_WITH_REPLY = """
            SELECT m.id, m.chat_id, m.sender_id, m.ciphertext, m.nonce, m.mac,
                   m.algorithm, m.kind, m.created_at, m.reply_to_id,
                   m.edited_at, m.forwarded_from_sender_nickname, m.forwarded_from_text,
                   u.username AS sender_username,
                   u.nickname AS sender_nickname,
                   u.avatar_path AS sender_avatar_path,
                   u.avatar_url AS sender_avatar_url,
                   r.ciphertext AS reply_ciphertext,
                   r.nonce AS reply_nonce,
                   r.mac AS reply_mac,
                   r.algorithm AS reply_algorithm,
                   r.kind AS reply_kind,
                   ru.nickname AS reply_sender_nickname
            FROM messages m
            JOIN users u ON u.id = m.sender_id
            LEFT JOIN messages r ON r.id = m.reply_to_id
            LEFT JOIN users ru ON ru.id = r.sender_id
            """;

    private final JdbcTemplate jdbc;

    public MessageRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public void insert(UUID id,
                       UUID chatId,
                       UUID senderId,
                       String ciphertext,
                       String nonce,
                       String mac,
                       String algorithm,
                       String kind,
                       Instant createdAt,
                       UUID replyToId,
                       String forwardedFromSenderNickname,
                       String forwardedFromText) {
        jdbc.update("""
                        INSERT INTO messages
                            (id, chat_id, sender_id, ciphertext, nonce, mac, algorithm, kind, created_at, reply_to_id,
                             forwarded_from_sender_nickname, forwarded_from_text)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                id.toString(),
                chatId.toString(),
                senderId.toString(),
                ciphertext,
                nonce,
                mac,
                algorithm,
                kind == null || kind.isBlank() ? "text" : kind,
                createdAt.toEpochMilli(),
                replyToId == null ? null : replyToId.toString(),
                forwardedFromSenderNickname,
                forwardedFromText);
    }

    public void updateContent(UUID messageId, String ciphertext, String nonce, String mac, Instant editedAt) {
        jdbc.update("""
                        UPDATE messages
                        SET ciphertext = ?, nonce = ?, mac = ?, edited_at = ?
                        WHERE id = ?
                        """,
                ciphertext, nonce, mac, editedAt.toEpochMilli(), messageId.toString());
    }

    public Optional<EncryptedMessage> findById(UUID messageId) {
        List<EncryptedMessage> rows = jdbc.query(
                SELECT_WITH_REPLY + " WHERE m.id = ?",
                MESSAGE_MAPPER, messageId.toString());
        return rows.stream().findFirst();
    }


    public Optional<EncryptedMessage> findLatestForChat(UUID chatId, UUID viewerId) {
        List<EncryptedMessage> rows = jdbc.query(
                SELECT_WITH_REPLY + """
                        WHERE m.chat_id = ?
                          AND NOT EXISTS (
                              SELECT 1 FROM message_hides h
                              WHERE h.message_id = m.id AND h.user_id = ?
                          )
                        ORDER BY m.created_at DESC, m.id DESC
                        LIMIT 1
                        """,
                MESSAGE_MAPPER, chatId.toString(), viewerId.toString());
        return rows.stream().findFirst();
    }





    public List<EncryptedMessage> listForChat(UUID chatId, UUID viewerId, int limit) {
        return jdbc.query("""
                        SELECT *
                        FROM (
                            """ + SELECT_WITH_REPLY + """
                            WHERE m.chat_id = ?
                              AND NOT EXISTS (
                                  SELECT 1 FROM message_hides h
                                  WHERE h.message_id = m.id AND h.user_id = ?
                              )
                            ORDER BY m.created_at DESC, m.id DESC
                            LIMIT ?
                        )
                        ORDER BY created_at ASC, id ASC
                        """,
                MESSAGE_MAPPER, chatId.toString(), viewerId.toString(), limit);
    }

    public void delete(UUID messageId) {
        jdbc.update("DELETE FROM message_hides WHERE message_id = ?", messageId.toString());
        jdbc.update("DELETE FROM message_pins WHERE message_id = ?", messageId.toString());
        jdbc.update("UPDATE messages SET reply_to_id = NULL WHERE reply_to_id = ?", messageId.toString());
        jdbc.update("DELETE FROM messages WHERE id = ?", messageId.toString());
    }

    public void hide(UUID userId, UUID messageId, Instant at) {
        jdbc.update("""
                        INSERT OR IGNORE INTO message_hides (user_id, message_id, created_at)
                        VALUES (?, ?, ?)
                        """,
                userId.toString(), messageId.toString(), at.toEpochMilli());
    }

    public void upsertRead(UUID chatId, UUID userId, UUID lastMessageId, Instant at) {
        jdbc.update("""
                        INSERT INTO chat_reads (chat_id, user_id, last_read_message_id, last_read_at)
                        VALUES (?, ?, ?, ?)
                        ON CONFLICT(chat_id, user_id) DO UPDATE SET
                            last_read_message_id = excluded.last_read_message_id,
                            last_read_at = excluded.last_read_at
                        """,
                chatId.toString(),
                userId.toString(),
                lastMessageId == null ? null : lastMessageId.toString(),
                at.toEpochMilli());
    }





    public int unreadCount(UUID chatId, UUID viewerId) {
        Integer count = jdbc.queryForObject("""
                        SELECT COUNT(*)
                        FROM messages m
                        WHERE m.chat_id = ?
                          AND m.sender_id <> ?
                          AND NOT EXISTS (
                              SELECT 1 FROM message_hides h
                              WHERE h.message_id = m.id AND h.user_id = ?
                          )
                          AND m.created_at > COALESCE((
                              SELECT r.last_read_at FROM chat_reads r
                              WHERE r.chat_id = m.chat_id AND r.user_id = ?
                          ), 0)
                        """,
                Integer.class,
                chatId.toString(), viewerId.toString(), viewerId.toString(), viewerId.toString());
        return count == null ? 0 : count;
    }

    public Optional<Instant> peerReadAt(UUID chatId, UUID viewerId) {
        List<Instant> rows = jdbc.query("""
                        SELECT last_read_at
                        FROM chat_reads
                        WHERE chat_id = ? AND user_id <> ?
                        ORDER BY last_read_at DESC
                        LIMIT 1
                        """,
                (rs, rowNum) -> Instant.ofEpochMilli(rs.getLong("last_read_at")),
                chatId.toString(), viewerId.toString());
        return rows.stream().findFirst();
    }

    public void pin(UUID userId, UUID messageId, String scope, Instant at) {
        jdbc.update("""
                        INSERT OR IGNORE INTO message_pins (message_id, user_id, scope, created_at)
                        VALUES (?, ?, ?, ?)
                        """,
                messageId.toString(), userId.toString(), scope, at.toEpochMilli());
    }

    public void unpin(UUID userId, UUID messageId, String scope) {
        if ("chat".equals(scope)) {

            jdbc.update("DELETE FROM message_pins WHERE message_id = ? AND scope = 'chat'",
                    messageId.toString());
        } else {
            jdbc.update("""
                            DELETE FROM message_pins
                            WHERE message_id = ? AND user_id = ? AND scope = 'me'
                            """,
                    messageId.toString(), userId.toString());
        }
    }





    public List<EncryptedMessage> pinnedForChat(UUID chatId, UUID viewerId) {
        return jdbc.query("""
                        SELECT *
                        FROM (
                            """ + SELECT_WITH_REPLY + """
                            WHERE m.chat_id = ?
                              AND NOT EXISTS (
                                  SELECT 1 FROM message_hides h
                                  WHERE h.message_id = m.id AND h.user_id = ?
                              )
                              AND EXISTS (
                                  SELECT 1 FROM message_pins p
                                  WHERE p.message_id = m.id
                                    AND (p.scope = 'chat' OR (p.scope = 'me' AND p.user_id = ?))
                              )
                            ORDER BY m.created_at DESC, m.id DESC
                        )
                        ORDER BY created_at ASC, id ASC
                        """,
                MESSAGE_MAPPER, chatId.toString(), viewerId.toString(), viewerId.toString());
    }


    public Map<UUID, String> pinScopes(UUID chatId, UUID viewerId) {
        Map<UUID, String> result = new HashMap<>();
        jdbc.query("""
                        SELECT message_id, weight
                        FROM (
                            SELECT p.message_id AS message_id,
                                   MAX(CASE WHEN p.scope = 'chat' THEN 2
                                            WHEN p.scope = 'me' AND p.user_id = ? THEN 1
                                            ELSE 0 END) AS weight
                            FROM message_pins p
                            JOIN messages m ON m.id = p.message_id
                            WHERE m.chat_id = ?
                            GROUP BY p.message_id
                        )
                        WHERE weight > 0
                        """,
                rs -> {
                    result.put(
                            UUID.fromString(rs.getString("message_id")),
                            rs.getInt("weight") == 2 ? "chat" : "me");
                },
                viewerId.toString(), chatId.toString());
        return result;
    }
}
