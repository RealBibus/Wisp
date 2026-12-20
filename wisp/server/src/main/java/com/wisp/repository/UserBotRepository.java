package com.wisp.repository;

import com.wisp.domain.UserBot;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.stereotype.Repository;

import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

@Repository
public class UserBotRepository {

    private static final String COLUMNS =
            "id, user_id, bot_user_id, name, description, api_key_hash, created_at, greeting, capabilities";

    private static final RowMapper<UserBot> BOT_MAPPER = (rs, rowNum) -> new UserBot(
            UUID.fromString(rs.getString("id")),
            UUID.fromString(rs.getString("user_id")),
            UUID.fromString(rs.getString("bot_user_id")),
            rs.getString("name"),
            rs.getString("description"),
            rs.getString("api_key_hash"),
            Instant.ofEpochMilli(rs.getLong("created_at")),
            rs.getString("greeting"),
            rs.getString("capabilities")
    );

    private final JdbcTemplate jdbc;

    public UserBotRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public void create(UserBot bot) {
        jdbc.update("""
                        INSERT INTO user_bots
                            (id, user_id, bot_user_id, name, description, api_key_hash, created_at, greeting, capabilities)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                bot.id().toString(),
                bot.userId().toString(),
                bot.botUserId().toString(),
                bot.name(),
                bot.description(),
                bot.apiKeyHash(),
                bot.createdAt().toEpochMilli(),
                bot.greeting(),
                bot.capabilities());
    }

    public List<UserBot> findByUserId(UUID userId) {
        return jdbc.query("SELECT " + COLUMNS + " FROM user_bots WHERE user_id = ? ORDER BY created_at DESC",
                BOT_MAPPER, userId.toString());
    }

    public Optional<UserBot> findById(UUID id) {
        List<UserBot> found = jdbc.query("SELECT " + COLUMNS + " FROM user_bots WHERE id = ?",
                BOT_MAPPER, id.toString());
        return found.stream().findFirst();
    }

    public Optional<UserBot> findByBotUserId(UUID botUserId) {
        List<UserBot> found = jdbc.query("SELECT " + COLUMNS + " FROM user_bots WHERE bot_user_id = ?",
                BOT_MAPPER, botUserId.toString());
        return found.stream().findFirst();
    }

    public Optional<UserBot> findOptionalByBotUserId(UUID botUserId) {
        return findByBotUserId(botUserId);
    }

    public boolean updateSettings(UUID id, UUID userId, String name, String description,
                                  String greeting, String capabilities) {
        return jdbc.update("""
                        UPDATE user_bots
                        SET name = ?, description = ?, greeting = ?, capabilities = ?
                        WHERE id = ? AND user_id = ?
                        """,
                name, description, greeting, capabilities, id.toString(), userId.toString()) == 1;
    }

    public Optional<UserBot> findByIdAndUserId(UUID id, UUID userId) {
        List<UserBot> found = jdbc.query("SELECT " + COLUMNS + " FROM user_bots WHERE id = ? AND user_id = ?",
                BOT_MAPPER, id.toString(), userId.toString());
        return found.stream().findFirst();
    }

    public boolean deleteByIdAndUserId(UUID id, UUID userId) {
        return jdbc.update("DELETE FROM user_bots WHERE id = ? AND user_id = ?",
                id.toString(), userId.toString()) == 1;
    }
}
