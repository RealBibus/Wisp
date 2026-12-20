package com.wisp.repository;

import com.wisp.domain.User;
import com.wisp.error.ApiException;
import org.springframework.dao.DataIntegrityViolationException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.stereotype.Repository;

import java.time.Instant;
import java.time.LocalDate;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

@Repository
public class UserRepository {

    private static final RowMapper<User> USER_MAPPER = (rs, rowNum) -> new User(
            UUID.fromString(rs.getString("id")),
            rs.getString("username"),
            rs.getString("nickname"),
            rs.getString("bio"),
            rs.getString("avatar_path"),
            rs.getString("avatar_url"),
            rs.getString("banner_path"),
            rs.getString("github_id"),
            rs.getString("telegram_id"),
            readAvatarColor(rs),
            Instant.ofEpochMilli(rs.getLong("created_at")),
            Instant.ofEpochMilli(rs.getLong("updated_at")),
            readBirthDate(rs),
            readBoolean(rs, "show_birth_date")
    );

    private static Integer readAvatarColor(java.sql.ResultSet rs) throws java.sql.SQLException {
        Object raw = rs.getObject("avatar_color");
        if (raw == null) return null;
        if (raw instanceof Number n) return n.intValue();
        try {
            return Integer.parseInt(raw.toString().trim());
        } catch (Exception ignored) {
            return null;
        }
    }

    private static LocalDate readBirthDate(java.sql.ResultSet rs) throws java.sql.SQLException {
        String value = rs.getString("birth_date");
        return value == null || value.isBlank() ? null : LocalDate.parse(value);
    }

    private static boolean readBoolean(java.sql.ResultSet rs, String column) throws java.sql.SQLException {
        Object value = rs.getObject(column);
        if (value == null) return false;
        if (value instanceof Number number) return number.intValue() != 0;
        return Boolean.parseBoolean(value.toString()) || "1".equals(value.toString());
    }

    private static final String COLUMNS =
            "id, username, nickname, bio, avatar_path, avatar_url, banner_path, github_id, telegram_id, avatar_color, created_at, updated_at, birth_date, show_birth_date";

    private final JdbcTemplate jdbc;

    public UserRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }


    public record ProfilePatch(String nickname, String username, String bio,
                               boolean birthDateSet, LocalDate birthDate,
                               boolean showBirthDateSet, Boolean showBirthDate) {
        public ProfilePatch(String nickname, String username, String bio) {
            this(nickname, username, bio, false, null, false, null);
        }
    }

    /** Admin role view of a user (used by the admin API). */
    public record AdminUserView(UUID id, String username, String nickname, boolean admin) {
    }

    public Optional<AdminUserView> findAdminView(UUID id) {
        List<AdminUserView> rows = jdbc.query(
                "SELECT id, username, nickname, is_admin FROM users WHERE id = ?",
                (rs, rowNum) -> new AdminUserView(
                        UUID.fromString(rs.getString("id")),
                        rs.getString("username"),
                        rs.getString("nickname"),
                        rs.getInt("is_admin") != 0),
                id.toString());
        return rows.stream().findFirst();
    }

    public void setAdmin(UUID id, boolean admin) {
        jdbc.update("UPDATE users SET is_admin = ? WHERE id = ?", admin ? 1 : 0, id.toString());
    }

    public void create(User user) {
        try {


            jdbc.update("""
                            INSERT INTO users
                                (id, username, nickname, email, password_hash, bio,
                                 avatar_path, avatar_url, banner_path, github_id, telegram_id, avatar_color, created_at, updated_at,
                                 birth_date, show_birth_date)
                            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                            """,
                    user.id().toString(),
                    user.username(),
                    user.nickname(),
                    user.id() + "@wisp.local",
                    "",
                    user.bio(),
                    user.avatarPath(),
                    user.avatarUrl(),
                    user.bannerPath(),
                    user.githubId(),
                    user.telegramId(),
                    user.avatarColor(),
                    user.createdAt().toEpochMilli(),
                    user.updatedAt().toEpochMilli(),
                    user.birthDate() == null ? null : user.birthDate().toString(),
                    user.showBirthDate() ? 1 : 0);
        } catch (DataIntegrityViolationException e) {
            throw mapUniqueViolation(e);
        }
    }


    public void assignAvatarColor(UUID id, int color) {
        jdbc.update("UPDATE users SET avatar_color = ? WHERE id = ? AND avatar_color IS NULL",
                color, id.toString());
    }


    public void updateLastSeen(UUID id, Instant at) {
        jdbc.update("UPDATE users SET last_seen_at = ? WHERE id = ?", at.toEpochMilli(), id.toString());
    }

    public Instant findLastSeen(UUID id) {
        List<Long> rows = jdbc.queryForList(
                "SELECT last_seen_at FROM users WHERE id = ?", Long.class, id.toString());
        if (rows.isEmpty() || rows.get(0) == null) {
            return null;
        }
        return Instant.ofEpochMilli(rows.get(0));
    }


    public Map<UUID, Instant> loadAllLastSeen() {
        Map<UUID, Instant> result = new HashMap<>();
        List<Map<String, Object>> rows = jdbc.queryForList(
                "SELECT id, last_seen_at FROM users WHERE last_seen_at IS NOT NULL");
        for (Map<String, Object> row : rows) {
            try {
                result.put(UUID.fromString(row.get("id").toString()),
                        Instant.ofEpochMilli(((Number) row.get("last_seen_at")).longValue()));
            } catch (Exception ignored) {

            }
        }
        return result;
    }

    public Optional<User> findById(UUID id) {
        List<User> users = jdbc.query(
                "SELECT " + COLUMNS + " FROM users WHERE id = ?",
                USER_MAPPER, id.toString());
        return users.stream().findFirst();
    }

    public Optional<User> findByUsername(String username) {
        if (username == null || username.isBlank()) {
            return Optional.empty();
        }
        List<User> users = jdbc.query(
                "SELECT " + COLUMNS + " FROM users WHERE username = ? LIMIT 1",
                USER_MAPPER, username);
        return users.stream().findFirst();
    }





    /**
     * Searches users by username, nickname or bio (bots are discoverable by the name
     * users see, not only by their generated username). LIKE is ASCII-case-insensitive
     * in SQLite; '!', '%' and '_' in the query are escaped.
     */
    public List<User> searchUsers(String query, UUID excludeId, int limit) {
        if (query == null || query.isBlank()) {
            return List.of();
        }
        StringBuilder escaped = new StringBuilder(query.length() + 2);
        for (int i = 0; i < query.length(); i++) {
            char c = query.charAt(i);
            if (c == '!' || c == '%' || c == '_') {
                escaped.append('!');
            }
            escaped.append(c);
        }
        String pattern = "%" + escaped + "%";
        return jdbc.query(
                "SELECT " + COLUMNS + " FROM users WHERE (username LIKE ? ESCAPE '!' "
                        + "OR nickname LIKE ? ESCAPE '!' OR bio LIKE ? ESCAPE '!') "
                        + "AND id <> ? ORDER BY username LIMIT ?",
                USER_MAPPER, pattern, pattern, pattern, excludeId.toString(), limit);
    }

    public Optional<User> findByGithubId(String githubId) {
        if (githubId == null || githubId.isBlank()) {
            return Optional.empty();
        }
        List<User> users = jdbc.query(
                "SELECT " + COLUMNS + " FROM users WHERE github_id = ? LIMIT 1",
                USER_MAPPER, githubId);
        return users.stream().findFirst();
    }

    public boolean usernameExists(String username) {
        Integer count = jdbc.queryForObject(
                "SELECT COUNT(1) FROM users WHERE username = ?", Integer.class, username);
        return count != null && count > 0;
    }

    public boolean isBot(UUID id) {
        Integer count = jdbc.queryForObject("""
                        SELECT COUNT(1)
                        FROM users u
                        WHERE u.id = ?
                          AND (
                              u.username IN ('wisp_official', 'wisp_test')
                              OR EXISTS (
                                  SELECT 1 FROM user_bots b WHERE b.bot_user_id = u.id
                              )
                          )
                        """,
                Integer.class, id.toString());
        return count != null && count > 0;
    }


    public void delete(UUID id) {
        jdbc.update("DELETE FROM users WHERE id = ?", id.toString());
    }

    public Optional<User> updateProfile(UUID id, ProfilePatch patch, Instant updatedAt) {
        jdbc.update("""
                        UPDATE users SET
                            nickname   = COALESCE(?, nickname),
                            username   = COALESCE(?, username),
                            bio        = COALESCE(?, bio),
                            birth_date = CASE WHEN ? = 1 THEN ? ELSE birth_date END,
                            show_birth_date = CASE WHEN ? = 1 THEN ? ELSE show_birth_date END,
                            updated_at = ?
                        WHERE id = ?
                        """,
                patch.nickname(), patch.username(), patch.bio(),
                patch.birthDateSet() ? 1 : 0,
                patch.birthDate() == null ? null : patch.birthDate().toString(),
                patch.showBirthDateSet() ? 1 : 0,
                patch.showBirthDateSet() ? (Boolean.TRUE.equals(patch.showBirthDate()) ? 1 : 0) : null,
                updatedAt.toEpochMilli(), id.toString());
        return findById(id);
    }

    public Optional<User> setAvatar(UUID id, String avatarPath, Instant updatedAt) {
        jdbc.update("UPDATE users SET avatar_path = ?, avatar_url = NULL, updated_at = ? WHERE id = ?",
                avatarPath, updatedAt.toEpochMilli(), id.toString());
        return findById(id);
    }

    public Optional<User> clearAvatar(UUID id, Instant updatedAt) {
        jdbc.update("UPDATE users SET avatar_path = NULL, avatar_url = NULL, updated_at = ? WHERE id = ?",
                updatedAt.toEpochMilli(), id.toString());
        return findById(id);
    }

    public Optional<User> setBanner(UUID id, String bannerPath, Instant updatedAt) {
        jdbc.update("UPDATE users SET banner_path = ?, updated_at = ? WHERE id = ?",
                bannerPath, updatedAt.toEpochMilli(), id.toString());
        return findById(id);
    }

    public Optional<User> clearBanner(UUID id, Instant updatedAt) {
        jdbc.update("UPDATE users SET banner_path = NULL, updated_at = ? WHERE id = ?",
                updatedAt.toEpochMilli(), id.toString());
        return findById(id);
    }

    private RuntimeException mapUniqueViolation(DataIntegrityViolationException e) {
        String message = e.getMostSpecificCause().getMessage();
        if (message != null) {
            if (message.contains("users.username")) {
                return ApiException.usernameTaken();
            }
            if (message.contains("users.github_id")) {
                return ApiException.githubAlreadyLinked();
            }
            if (message.contains("users.telegram_id")) {
                return new ApiException(org.springframework.http.HttpStatus.CONFLICT,
                        "TELEGRAM_ALREADY_LINKED", "Этот Telegram уже привязан к другому аккаунту");
            }
        }
        return e;
    }

    public Optional<User> findByTelegramId(String telegramId) {
        if (telegramId == null || telegramId.isBlank()) {
            return Optional.empty();
        }
        List<User> users = jdbc.query(
                "SELECT " + COLUMNS + " FROM users WHERE telegram_id = ? LIMIT 1",
                USER_MAPPER, telegramId);
        return users.stream().findFirst();
    }
}
