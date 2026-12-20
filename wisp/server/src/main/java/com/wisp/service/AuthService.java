package com.wisp.service;

import com.wisp.config.AppProperties;
import com.wisp.domain.Session;
import com.wisp.domain.User;
import com.wisp.error.ApiException;
import com.wisp.github.GitHubClient;
import com.wisp.media.DefaultAvatarService;
import com.wisp.repository.ServerTokenRepository.StoredServerToken;
import com.wisp.repository.SessionRepository;
import com.wisp.repository.UserRepository;
import com.wisp.security.TokenService;
import com.wisp.service.official.OfficialBotService;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;
import org.springframework.transaction.support.TransactionSynchronization;
import org.springframework.transaction.support.TransactionSynchronizationManager;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Duration;
import java.time.Instant;
import java.util.Base64;
import java.util.HexFormat;
import java.util.Locale;
import java.util.Optional;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;





@Service
public class AuthService {

    private final UserRepository users;
    private final SessionRepository sessions;
    private final TokenService tokens;
    private final ServerTokenService serverTokens;
    private final DefaultAvatarService avatars;
    private final com.wisp.media.MediaStore mediaStore;
    private final OfficialBotService officialBotMessages;
    private final Duration refreshTtl;
    private final SecureRandom random = new SecureRandom();
    private final ConcurrentHashMap<UUID, Object> activationLocks = new ConcurrentHashMap<>();

    public record SessionMeta(String userAgent, String ip, String device, String platform,
                              String city, String api) {
        public SessionMeta(String userAgent, String ip) {
            this(userAgent, ip, "", "", null, "unknown");
        }

        public SessionMeta {
            if (api == null || api.isBlank()) {
                api = "unknown";
            }
        }
    }

    public record AuthResult(User user, String accessToken, String refreshToken, Instant expiresAt) {
    }

    private record RefreshToken(String raw, String hash) {
    }

    public AuthService(UserRepository users,
                       SessionRepository sessions,
                       TokenService tokens,
                       ServerTokenService serverTokens,
                       DefaultAvatarService avatars,
                       com.wisp.media.MediaStore mediaStore,
                       AppProperties properties,
                       OfficialBotService officialBotMessages) {
        this.users = users;
        this.sessions = sessions;
        this.tokens = tokens;
        this.serverTokens = serverTokens;
        this.avatars = avatars;
        this.mediaStore = mediaStore;
        this.officialBotMessages = officialBotMessages;
        this.refreshTtl = properties.refreshTokenTtl();
    }





    @Transactional
    public AuthResult loginWithServerToken(String rawToken, SessionMeta meta) {
        String raw = ServerTokenService.normalize(rawToken);
        if (!ServerTokenService.validFormat(raw)) {
            throw ApiException.invalidServerToken();
        }

        StoredServerToken stored = serverTokens.find(raw)
                .orElseThrow(ApiException::invalidServerToken);
        if (stored.revokedAt() != null) {
            throw ApiException.invalidServerToken();
        }

        if (stored.userId() != null) {
            User user = users.findById(stored.userId())
                    .orElseThrow(ApiException::invalidServerToken);
            serverTokens.touch(stored.id());
            return issue(user, meta);
        }

        synchronized (activationLocks.computeIfAbsent(stored.id(), ignored -> new Object())) {
            StoredServerToken fresh = serverTokens.find(raw)
                    .orElseThrow(ApiException::invalidServerToken);
            if (fresh.revokedAt() != null) {
                throw ApiException.invalidServerToken();
            }
            if (fresh.userId() != null) {
                User user = users.findById(fresh.userId())
                        .orElseThrow(ApiException::invalidServerToken);
                serverTokens.touch(fresh.id());
                return issue(user, meta);
            }

            User created = newTokenUser();
            users.create(created);
            if (!serverTokens.bind(fresh.id(), created.id())) {


                users.delete(created.id());
                StoredServerToken bound = serverTokens.find(raw)
                        .orElseThrow(ApiException::invalidServerToken);
                if (bound.userId() == null) {
                    throw ApiException.invalidServerToken();
                }
                return issue(users.findById(bound.userId())
                        .orElseThrow(ApiException::invalidServerToken), meta);
            }
            avatars.generateForUser(created);
            serverTokens.touch(fresh.id());
            return issue(created, meta);
        }
    }


    @Transactional
    public AuthResult loginWithGithub(GitHubClient.Profile profile, SessionMeta meta) {
        String githubId = Long.toString(profile.id());
        Optional<User> existing = users.findByGithubId(githubId);
        if (existing.isPresent()) {
            return issue(existing.get(), meta);
        }

        User created = newGithubUser(profile);
        try {
            users.create(created);
        } catch (ApiException e) {
            if ("GITHUB_ALREADY_LINKED".equals(e.code())) {
                return issue(users.findByGithubId(githubId)
                        .orElseThrow(ApiException::githubAuthFailed), meta);
            }
            throw e;
        }
        avatars.generateForUser(created);
        return issue(created, meta);
    }


    @Transactional
    public AuthResult loginWithTelegram(com.wisp.telegram.TelegramLoginService.Profile profile, SessionMeta meta) {
        String telegramId = Long.toString(profile.id());
        Optional<User> existing = users.findByTelegramId(telegramId);
        if (existing.isPresent()) {
            return issue(existing.get(), meta);
        }

        User created = newTelegramUser(profile);
        try {
            users.create(created);
        } catch (ApiException e) {
            if ("TELEGRAM_ALREADY_LINKED".equals(e.code())) {
                return issue(users.findByTelegramId(telegramId)
                        .orElseThrow(ApiException::githubAuthFailed), meta);
            }
            throw e;
        }
        avatars.generateForUser(created);
        return issue(created, meta);
    }








    @Transactional(noRollbackFor = ApiException.class)
    public AuthResult refresh(String rawToken, SessionMeta meta) {
        String raw = rawToken == null ? "" : rawToken.trim();
        if (raw.isEmpty()) {
            throw ApiException.invalidRefreshToken();
        }

        Session session = sessions.findByTokenHash(hashToken(raw))
                .orElseThrow(ApiException::invalidRefreshToken);

        if (session.revokedAt() != null) {
            sessions.revokeAllForUser(session.userId());
            throw ApiException.invalidRefreshToken();
        }

        if (Instant.now().isAfter(session.expiresAt())) {
            sessions.revoke(session.id());
            throw ApiException.invalidRefreshToken();
        }

        User user = users.findById(session.userId()).orElseGet(() -> {
            sessions.revokeAllForUser(session.userId());
            throw ApiException.invalidRefreshToken();
        });

        RefreshToken refresh = newRefreshToken();
        Session newSession = createSession(user.id(), refresh.hash(), meta);

        if (!sessions.rotate(session.id(), newSession.id())) {
            sessions.delete(newSession.id());
            sessions.revokeAllForUser(user.id());
            throw ApiException.invalidRefreshToken();
        }

        TokenService.Issued access = tokens.issue(user.id(), newSession.id());
        return new AuthResult(user, access.token(), refresh.raw(), access.expiresAt());
    }

    public void logout(String rawToken) {
        String raw = rawToken == null ? "" : rawToken.trim();
        if (raw.isEmpty()) {
            return;
        }
        sessions.findByTokenHash(hashToken(raw)).ifPresent(session -> {
            if (session.revokedAt() == null) {
                sessions.revoke(session.id());
            }
        });
    }

    private User newTokenUser() {
        String username = uniqueUsername("ping_" + randomLower(8));
        String nickname = "Ping " + randomUpper(4);
        Instant now = Instant.now();
        return new User(UUID.randomUUID(), username, nickname, "", null, null, null, null,
                null, avatars.randomColor(), now, now);
    }

    private User newGithubUser(GitHubClient.Profile profile) {
        String username = uniqueUsername(sanitizeGithubLogin(profile.login()));
        String nickname = githubNickname(profile);
        String avatarUrl = profile.avatarUrl() != null
                && (profile.avatarUrl().startsWith("https://") || profile.avatarUrl().startsWith("http://"))
                ? profile.avatarUrl()
                : null;
        Instant now = Instant.now();
        return new User(UUID.randomUUID(), username, nickname, "", null, avatarUrl, null,
                Long.toString(profile.id()), null, avatars.randomColor(), now, now);
    }

    private User newTelegramUser(com.wisp.telegram.TelegramLoginService.Profile profile) {
        String username = uniqueUsername(sanitizeTelegramLogin(profile.username(), profile.id()));
        String nickname = telegramNickname(profile.displayName(), profile.username());
        String avatarPath = null;
        if (profile.photo() != null && profile.photo().length > 0) {
            try {
                avatarPath = mediaStore.saveAvatarBytes(profile.photo());
            } catch (Exception ignored) {

            }
        }
        String avatarUrl = profile.photoUrl() != null
                && (profile.photoUrl().startsWith("https://") || profile.photoUrl().startsWith("http://"))
                ? profile.photoUrl() : null;
        Instant now = Instant.now();
        return new User(UUID.randomUUID(), username, nickname, "", avatarPath, avatarUrl, null,
                null, Long.toString(profile.id()), avatars.randomColor(), now, now);
    }

    private static String sanitizeTelegramLogin(String username, long telegramId) {
        String lower = username == null ? "" : username.toLowerCase(java.util.Locale.ROOT);
        StringBuilder builder = new StringBuilder();
        for (char c : lower.toCharArray()) {
            builder.append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' ? c : '_');
        }
        String value = builder.toString();
        if (value.isEmpty() || value.charAt(0) < 'a' || value.charAt(0) > 'z') {
            value = "tg_" + (value.isEmpty() ? Long.toString(telegramId) : value);
        }
        if (value.length() > 32) {
            value = value.substring(0, 32);
        }
        return value;
    }

    private static String telegramNickname(String displayName, String username) {
        String raw = displayName == null || displayName.isBlank()
                ? (username == null || username.isBlank() ? "Telegram user" : username)
                : displayName;
        String clean = raw.trim();
        if (clean.codePointCount(0, clean.length()) > 50) {
            int end = clean.offsetByCodePoints(0, 50);
            clean = clean.substring(0, end);
        }
        Validation.Checked checked = Validation.nickname(clean);
        return checked.hasError() ? "Telegram user" : checked.value();
    }

    private String uniqueUsername(String base) {
        String candidate = base;
        for (int attempt = 0; attempt < 40; attempt++) {
            if (!Validation.username(candidate).hasError() && !users.usernameExists(candidate)) {
                return candidate;
            }
            String suffix = "_" + randomLower(4);
            int keep = Math.max(1, 32 - suffix.length());
            candidate = (candidate.length() > keep ? candidate.substring(0, keep) : candidate) + suffix;
        }
        throw new ApiException(org.springframework.http.HttpStatus.INTERNAL_SERVER_ERROR,
                "INTERNAL", "Не удалось подобрать имя пользователя");
    }

    private static String sanitizeGithubLogin(String login) {
        String lower = login == null ? "" : login.toLowerCase(Locale.ROOT);
        StringBuilder builder = new StringBuilder();
        for (char c : lower.toCharArray()) {
            builder.append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' ? c : '_');
        }
        String value = builder.toString();
        if (value.isEmpty() || value.charAt(0) < 'a' || value.charAt(0) > 'z') {
            value = "gh_" + value;
        }
        if (value.length() > 32) {
            value = value.substring(0, 32);
        }
        return value;
    }

    private static String githubNickname(GitHubClient.Profile profile) {
        String raw = profile.name() == null || profile.name().isBlank()
                ? profile.login()
                : profile.name();
        String clean = raw == null ? "" : raw.trim();
        if (clean.codePointCount(0, clean.length()) > 50) {
            int end = clean.offsetByCodePoints(0, 50);
            clean = clean.substring(0, end);
        }
        Validation.Checked checked = Validation.nickname(clean);
        return checked.hasError() ? "GitHub user" : checked.value();
    }

    private AuthResult issue(User user, SessionMeta meta) {
        RefreshToken refresh = newRefreshToken();
        Session session = createSession(user.id(), refresh.hash(), meta);
        TokenService.Issued access = tokens.issue(user.id(), session.id());
        notifyOfficialBot(user, session, meta.api());
        return new AuthResult(user, access.token(), refresh.raw(), access.expiresAt());
    }

    private Session createSession(UUID userId, String tokenHash, SessionMeta meta) {
        Instant now = Instant.now();
        Session session = new Session(
                UUID.randomUUID(),
                userId,
                tokenHash,
                now.plus(refreshTtl),
                now,
                null,
                truncate(meta.userAgent(), 512),
                truncate(meta.ip(), 64),
                truncate(meta.device(), 128),
                truncate(meta.platform(), 64),
                meta.city() == null || meta.city().isBlank() ? null : truncate(meta.city(), 128),
                now
        );
        sessions.create(session);
        return session;
    }

    private void notifyOfficialBot(User user, Session session, String api) {
        try {
            if (TransactionSynchronizationManager.isSynchronizationActive()
                    && TransactionSynchronizationManager.isActualTransactionActive()) {
                TransactionSynchronizationManager.registerSynchronization(new TransactionSynchronization() {
                    @Override
                    public void afterCommit() {
                        sendOfficialBotMessage(user, session, api);
                    }
                });
            } else {
                sendOfficialBotMessage(user, session, api);
            }
        } catch (RuntimeException ignored) {
            // Official bot delivery must never break authentication.
        }
    }

    private void sendOfficialBotMessage(User user, Session session, String api) {
        try {
            officialBotMessages.onLogin(user, session, api);
        } catch (RuntimeException ignored) {
            // The login has already committed; bot delivery is best effort.
        }
    }

    private RefreshToken newRefreshToken() {
        byte[] bytes = new byte[32];
        random.nextBytes(bytes);
        String raw = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
        return new RefreshToken(raw, hashToken(raw));
    }

    private String randomLower(int length) {
        return randomString(length, "abcdefghijklmnopqrstuvwxyz0123456789");
    }

    private String randomUpper(int length) {
        return randomString(length, "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
    }

    private String randomString(int length, String alphabet) {
        StringBuilder builder = new StringBuilder(length);
        for (int i = 0; i < length; i++) {
            builder.append(alphabet.charAt(random.nextInt(alphabet.length())));
        }
        return builder.toString();
    }

    static String hashToken(String raw) {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            return HexFormat.of().formatHex(digest.digest(raw.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException("SHA-256 is not available", e);
        }
    }

    private static String truncate(String value, int max) {
        if (value == null) {
            return "";
        }
        if (value.length() <= max) {
            return value;
        }
        int end = max;
        if (Character.isHighSurrogate(value.charAt(end - 1))) {
            end--;
        }
        return value.substring(0, end);
    }
}
