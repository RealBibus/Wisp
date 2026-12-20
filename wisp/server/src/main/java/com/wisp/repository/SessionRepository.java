package com.wisp.repository;

import com.wisp.domain.Session;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.stereotype.Repository;

import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

@Repository
public class SessionRepository {

    private static final String COLUMNS =
            "id, user_id, token_hash, expires_at, created_at, revoked_at, user_agent, ip, "
                    + "device, platform, city, last_seen_at";

    private static final RowMapper<Session> SESSION_MAPPER = (rs, rowNum) -> {
        long revokedAt = rs.getLong("revoked_at");
        boolean revokedNull = rs.wasNull();
        long lastSeenAt = rs.getLong("last_seen_at");
        boolean lastSeenNull = rs.wasNull();
        return new Session(
                UUID.fromString(rs.getString("id")),
                UUID.fromString(rs.getString("user_id")),
                rs.getString("token_hash"),
                Instant.ofEpochMilli(rs.getLong("expires_at")),
                Instant.ofEpochMilli(rs.getLong("created_at")),
                revokedNull ? null : Instant.ofEpochMilli(revokedAt),
                rs.getString("user_agent"),
                rs.getString("ip"),
                rs.getString("device"),
                rs.getString("platform"),
                rs.getString("city"),
                lastSeenNull ? null : Instant.ofEpochMilli(lastSeenAt)
        );
    };

    private final JdbcTemplate jdbc;

    public SessionRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public void create(Session session) {
        jdbc.update("""
                        INSERT INTO refresh_tokens
                            (id, user_id, token_hash, expires_at, created_at, user_agent, ip,
                             device, platform, city, last_seen_at)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                session.id().toString(),
                session.userId().toString(),
                session.tokenHash(),
                session.expiresAt().toEpochMilli(),
                session.createdAt().toEpochMilli(),
                session.userAgent(),
                session.ip(),
                session.device(),
                session.platform(),
                session.city(),
                session.lastSeenAt() == null ? null : session.lastSeenAt().toEpochMilli());
    }

    public Optional<Session> findByTokenHash(String tokenHash) {
        List<Session> sessions = jdbc.query(
                "SELECT " + COLUMNS + " FROM refresh_tokens WHERE token_hash = ?",
                SESSION_MAPPER, tokenHash);
        return sessions.stream().findFirst();
    }

    public List<Session> findActiveByUserId(UUID userId, Instant now) {
        return jdbc.query(
                "SELECT " + COLUMNS + " FROM refresh_tokens "
                        + "WHERE user_id = ? AND revoked_at IS NULL AND expires_at > ? "
                        + "ORDER BY created_at DESC",
                SESSION_MAPPER, userId.toString(), now.toEpochMilli());
    }

    public void revoke(UUID id) {
        jdbc.update("UPDATE refresh_tokens SET revoked_at = COALESCE(revoked_at, ?) WHERE id = ?",
                System.currentTimeMillis(), id.toString());
    }

    public boolean revokeOwnedActive(UUID id, UUID userId, Instant now) {
        int updated = jdbc.update("""
                        UPDATE refresh_tokens
                        SET revoked_at = ?, last_seen_at = ?
                        WHERE id = ? AND user_id = ? AND revoked_at IS NULL AND expires_at > ?
                        """,
                now.toEpochMilli(), now.toEpochMilli(), id.toString(), userId.toString(), now.toEpochMilli());
        return updated == 1;
    }

    public int revokeOtherActiveForUser(UUID userId, UUID currentSessionId, Instant now) {
        if (currentSessionId == null) {
            return jdbc.update("""
                            UPDATE refresh_tokens
                            SET revoked_at = ?, last_seen_at = ?
                            WHERE user_id = ? AND revoked_at IS NULL AND expires_at > ?
                            """,
                    now.toEpochMilli(), now.toEpochMilli(), userId.toString(), now.toEpochMilli());
        }
        return jdbc.update("""
                        UPDATE refresh_tokens
                        SET revoked_at = ?, last_seen_at = ?
                        WHERE user_id = ? AND id <> ? AND revoked_at IS NULL AND expires_at > ?
                        """,
                now.toEpochMilli(), now.toEpochMilli(), userId.toString(), currentSessionId.toString(), now.toEpochMilli());
    }

    public boolean rotate(UUID id, UUID replacementId) {
        int updated = jdbc.update("""
                        UPDATE refresh_tokens
                        SET revoked_at = ?, replaced_by_id = ?, last_seen_at = ?
                        WHERE id = ? AND revoked_at IS NULL
                        """,
                System.currentTimeMillis(), replacementId.toString(), System.currentTimeMillis(), id.toString());
        return updated == 1;
    }

    public void revokeAllForUser(UUID userId) {
        jdbc.update("UPDATE refresh_tokens SET revoked_at = ? WHERE user_id = ? AND revoked_at IS NULL",
                System.currentTimeMillis(), userId.toString());
    }

    public void delete(UUID id) {
        jdbc.update("DELETE FROM refresh_tokens WHERE id = ?", id.toString());
    }
}
