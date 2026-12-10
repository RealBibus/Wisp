package com.wisp.repository;

import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Repository;

import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

@Repository
public class IgnisIdentityRepository {

    public record IgnisIdentity(UUID userId, String x25519Pub, String xwingPub) {
    }

    private final JdbcTemplate jdbc;

    public IgnisIdentityRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public void upsert(UUID userId, String x25519Pub, String xwingPub) {
        jdbc.update("""
                INSERT INTO ignis_identity (user_id, x25519_pub, xwing_pub, updated_at)
                VALUES (?, ?, ?, ?)
                ON CONFLICT (user_id) DO UPDATE
                SET x25519_pub = excluded.x25519_pub,
                    xwing_pub  = excluded.xwing_pub,
                    updated_at = excluded.updated_at
                """,
                userId.toString(), x25519Pub, xwingPub, System.currentTimeMillis());
    }

    public Optional<IgnisIdentity> find(UUID userId) {
        List<Map<String, Object>> rows = jdbc.queryForList(
                "SELECT user_id, x25519_pub, xwing_pub FROM ignis_identity WHERE user_id = ?",
                userId.toString());
        if (rows.isEmpty()) {
            return Optional.empty();
        }
        Map<String, Object> row = rows.get(0);
        try {
            return Optional.of(new IgnisIdentity(
                    UUID.fromString(row.get("user_id").toString()),
                    row.get("x25519_pub").toString(),
                    row.get("xwing_pub").toString()));
        } catch (Exception e) {
            return Optional.empty();
        }
    }

    public void delete(UUID userId) {
        jdbc.update("DELETE FROM ignis_identity WHERE user_id = ?", userId.toString());
    }
}
