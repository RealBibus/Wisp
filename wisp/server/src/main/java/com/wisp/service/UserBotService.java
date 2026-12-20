package com.wisp.service;

import com.wisp.domain.User;
import com.wisp.domain.UserBot;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.media.DefaultAvatarService;
import com.wisp.repository.UserBotRepository;
import com.wisp.repository.UserRepository;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Instant;
import java.util.Base64;
import java.util.HexFormat;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

@Service
public class UserBotService {

    private static final int MAX_NAME_CODE_POINTS = 100;
    private static final int MAX_DESCRIPTION_CODE_POINTS = 1000;

    private final UserBotRepository bots;
    private final UserRepository users;
    private final DefaultAvatarService avatars;
    private final SecureRandom random = new SecureRandom();

    public record CreatedBot(UserBot bot, String apiKey) {
    }

    public UserBotService(UserBotRepository bots, UserRepository users, DefaultAvatarService avatars) {
        this.bots = bots;
        this.users = users;
        this.avatars = avatars;
    }

    @Transactional
    public CreatedBot create(UUID ownerId, String rawName, String rawDescription) {
        return create(ownerId, rawName, rawDescription, "", "echo");
    }

    @Transactional
    public CreatedBot create(UUID ownerId, String rawName, String rawDescription,
                             String rawGreeting, String rawCapabilities) {
        String name = validateName(rawName);
        String description = validateDescription(rawDescription);
        String greeting = validateGreeting(rawGreeting);
        String capabilities = validateCapabilities(rawCapabilities);
        User botUser = createBotUser(name, description);
        String apiKey = newApiKey();
        UserBot bot = new UserBot(
                UUID.randomUUID(), ownerId, botUser.id(), name, description,
                hashApiKey(apiKey), Instant.now(), greeting, capabilities);
        bots.create(bot);
        return new CreatedBot(bot, apiKey);
    }

    public List<UserBot> list(UUID ownerId) {
        return bots.findByUserId(ownerId);
    }

    public UserBot find(UUID botId) {
        return bots.findById(botId).orElseThrow(ApiException::notFound);
    }

    public UserBot findByBotUserId(UUID botUserId) {
        return bots.findByBotUserId(botUserId).orElseThrow(ApiException::notFound);
    }

    public Optional<UserBot> findOptionalByBotUserId(UUID botUserId) {
        return bots.findOptionalByBotUserId(botUserId);
    }

    @Transactional
    public UserBot update(UUID ownerId, UUID botId, String rawName, String rawDescription,
                          String rawGreeting, String rawCapabilities) {
        bots.findByIdAndUserId(botId, ownerId).orElseThrow(ApiException::notFound);
        String name = validateName(rawName);
        String description = validateDescription(rawDescription);
        String greeting = validateGreeting(rawGreeting);
        String capabilities = validateCapabilities(rawCapabilities);
        if (!bots.updateSettings(botId, ownerId, name, description, greeting, capabilities)) {
            throw ApiException.notFound();
        }
        return bots.findById(botId).orElseThrow(ApiException::notFound);
    }

    /** The backing user account of a bot (exposes username/botUserId for discovery). */
    public Optional<User> botUser(UserBot bot) {
        return users.findById(bot.botUserId());
    }

    public UserBot authenticate(UUID botId, String rawApiKey) {
        UserBot bot = bots.findById(botId).orElseThrow(UserBotService::unauthorized);
        if (rawApiKey == null || rawApiKey.isBlank()) {
            throw unauthorized();
        }
        String actual = hashApiKey(rawApiKey.trim());
        if (!MessageDigest.isEqual(actual.getBytes(StandardCharsets.US_ASCII),
                bot.apiKeyHash().getBytes(StandardCharsets.US_ASCII))) {
            throw unauthorized();
        }
        return bot;
    }

    @Transactional
    public void delete(UUID ownerId, UUID botId) {
        UserBot bot = bots.findByIdAndUserId(botId, ownerId).orElseThrow(ApiException::notFound);
        if (!bots.deleteByIdAndUserId(botId, ownerId)) {
            throw ApiException.notFound();
        }
        users.delete(bot.botUserId());
    }

    private User createBotUser(String name, String description) {
        Instant now = Instant.now();
        User user = new User(
                UUID.randomUUID(), uniqueUsername(), name, description,
                null, null, null, null, null, avatars.randomColor(), now, now);
        users.create(user);
        avatars.generateForUser(user);
        return user;
    }

    private String uniqueUsername() {
        for (int attempt = 0; attempt < 50; attempt++) {
            String candidate = "bot_" + randomString(12);
            if (!Validation.username(candidate).hasError() && !users.usernameExists(candidate)) {
                return candidate;
            }
        }
        throw new IllegalStateException("Unable to allocate bot username");
    }

    private String randomString(int length) {
        String alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        StringBuilder result = new StringBuilder(length);
        for (int i = 0; i < length; i++) {
            result.append(alphabet.charAt(random.nextInt(alphabet.length())));
        }
        return result.toString();
    }

    private String newApiKey() {
        byte[] bytes = new byte[32];
        random.nextBytes(bytes);
        try {
            return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
        } finally {
            java.util.Arrays.fill(bytes, (byte) 0);
        }
    }

    private static String hashApiKey(String apiKey) {
        try {
            return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256")
                    .digest(apiKey.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException("SHA-256 is not available", e);
        }
    }

    private static String validateGreeting(String raw) {
        if (raw == null || raw.isBlank()) return "";
        String greeting = raw.strip();
        if (greeting.codePointCount(0, greeting.length()) > MAX_DESCRIPTION_CODE_POINTS
                || greeting.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of("greeting", "некорректное приветствие"));
        }
        return greeting;
    }

    private static String validateCapabilities(String raw) {
        if (raw == null || raw.isBlank()) return "echo";
        java.util.Set<String> allowed = java.util.Set.of("time", "weather", "echo");
        java.util.Set<String> result = new java.util.LinkedHashSet<>();
        for (String item : raw.toLowerCase(java.util.Locale.ROOT).split("[,;\\s]+")) {
            if (item.isBlank()) continue;
            if (!allowed.contains(item)) {
                throw new ValidationException(Map.of("capabilities", "unknown capability: " + item));
            }
            result.add(item);
        }
        if (result.isEmpty()) result.add("echo");
        return String.join(",", result);
    }

    private static String validateName(String rawName) {
        if (rawName == null || rawName.isBlank()) {
            throw new ValidationException(Map.of("name", "укажите название бота"));
        }
        String name = rawName.trim();
        if (name.codePointCount(0, name.length()) > MAX_NAME_CODE_POINTS
                || name.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of("name", "некорректное название бота"));
        }
        return name;
    }

    private static String validateDescription(String rawDescription) {
        if (rawDescription == null) {
            return "";
        }
        String description = rawDescription.trim();
        if (description.codePointCount(0, description.length()) > MAX_DESCRIPTION_CODE_POINTS
                || description.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of("description", "некорректное описание бота"));
        }
        return description;
    }

    private static ApiException unauthorized() {
        return new ApiException(HttpStatus.UNAUTHORIZED, "BOT_API_UNAUTHORIZED",
                "Invalid bot API key");
    }
}
