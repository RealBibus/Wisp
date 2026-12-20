package com.wisp.telegram;

import com.wisp.config.AppProperties;
import com.wisp.error.ApiException;
import com.wisp.service.AuthService;
import com.wisp.web.dto.ApiDtos;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.time.Duration;
import java.time.Instant;
import java.util.HexFormat;
import java.util.Locale;
import java.util.Map;
import java.util.TreeMap;

@Service
public class TelegramWidgetService {

    private static final Duration MAX_AUTH_AGE = Duration.ofHours(24);
    private static final Duration MAX_FUTURE_SKEW = Duration.ofMinutes(5);

    private final AppProperties properties;
    private final AuthService auth;

    public TelegramWidgetService(AppProperties properties, AuthService auth) {
        this.properties = properties;
        this.auth = auth;
    }

    public AuthService.AuthResult login(ApiDtos.TelegramWidgetLoginRequest request,
                                        AuthService.SessionMeta meta) {
        if (!properties.telegramConfigured()) {
            throw new ApiException(HttpStatus.SERVICE_UNAVAILABLE, "TELEGRAM_NOT_CONFIGURED",
                    "Вход через Telegram не настроен на сервере (нужен TELEGRAM_BOT_TOKEN)");
        }
        verify(request);

        String lastName = request.lastName() == null ? "" : request.lastName();
        String displayName = (request.firstName() + " " + lastName).trim();
        if (displayName.isBlank()) {
            displayName = request.username() == null || request.username().isBlank()
                    ? "Telegram user" : request.username();
        }
        TelegramLoginService.Profile profile = new TelegramLoginService.Profile(
                request.id(), request.username(), displayName, null, null, validPhotoUrl(request.photoUrl()));
        return auth.loginWithTelegram(profile, meta);
    }

    public void verify(ApiDtos.TelegramWidgetLoginRequest request) {
        if (request == null || request.id() <= 0 || request.authDate() <= 0
                || request.firstName() == null || request.hash() == null || request.hash().isBlank()) {
            throw invalid();
        }

        Map<String, String> values = new TreeMap<>();
        values.put("auth_date", Long.toString(request.authDate()));
        values.put("first_name", request.firstName());
        values.put("id", Long.toString(request.id()));
        putIfPresent(values, "last_name", request.lastName());
        putIfPresent(values, "photo_url", request.photoUrl());
        putIfPresent(values, "username", request.username());

        String dataCheckString = String.join("\n", values.entrySet().stream()
                .map(entry -> entry.getKey() + "=" + entry.getValue())
                .toList());
        String expected = hmacSha256(properties.telegramBotToken(), dataCheckString);
        String actual = request.hash().toLowerCase(Locale.ROOT);
        if (actual.length() != 64 || !actual.matches("[0-9a-f]{64}")
                || !MessageDigest.isEqual(expected.getBytes(StandardCharsets.US_ASCII),
                actual.getBytes(StandardCharsets.US_ASCII))) {
            throw invalid();
        }

        Instant authenticatedAt;
        try {
            authenticatedAt = Instant.ofEpochSecond(request.authDate());
        } catch (RuntimeException e) {
            throw invalid();
        }
        Instant now = Instant.now();
        if (authenticatedAt.isAfter(now.plus(MAX_FUTURE_SKEW))
                || authenticatedAt.isBefore(now.minus(MAX_AUTH_AGE))) {
            throw new ApiException(HttpStatus.UNAUTHORIZED, "TELEGRAM_AUTH_EXPIRED",
                    "Время данных входа через Telegram истекло");
        }
    }

    private static void putIfPresent(Map<String, String> values, String key, String value) {
        if (value != null) {
            values.put(key, value);
        }
    }

    private static String validPhotoUrl(String value) {
        if (value == null || !(value.startsWith("https://") || value.startsWith("http://"))) {
            return null;
        }
        return value;
    }

    private static String hmacSha256(String botToken, String dataCheckString) {
        try {
            byte[] secret = MessageDigest.getInstance("SHA-256")
                    .digest(botToken.getBytes(StandardCharsets.UTF_8));
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(secret, "HmacSHA256"));
            return HexFormat.of().formatHex(mac.doFinal(dataCheckString.getBytes(StandardCharsets.UTF_8)));
        } catch (Exception e) {
            throw new IllegalStateException("Unable to verify Telegram login", e);
        }
    }

    private static ApiException invalid() {
        return new ApiException(HttpStatus.UNAUTHORIZED, "TELEGRAM_AUTH_FAILED",
                "Недействительные данные входа через Telegram");
    }
}
