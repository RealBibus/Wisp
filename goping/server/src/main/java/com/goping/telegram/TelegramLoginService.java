package com.goping.telegram;

import com.goping.config.AppProperties;
import com.goping.error.ApiException;
import com.goping.service.AuthService;
import jakarta.annotation.PostConstruct;
import jakarta.annotation.PreDestroy;
import org.springframework.stereotype.Service;

import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.security.SecureRandom;
import java.time.Duration;
import java.time.Instant;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Вход через Telegram без браузера и домена: приложение открывает
 * https://t.me/{bot}?start={state}, пользователь нажимает START, бот получает
 * команду через длинный опрос getUpdates и связывает state с профилем.
 * Клиент забирает сессию через poll — как в GitHub-флоу.
 */
@Service
public class TelegramLoginService {

    private static final org.slf4j.Logger log =
            org.slf4j.LoggerFactory.getLogger(TelegramLoginService.class);

    private static final Duration STATE_TTL = Duration.ofMinutes(10);
    private static final String API = "https://api.telegram.org";

    private final AppProperties properties;
    private final AuthService auth;
    // api.telegram.org недоступен из некоторых сетей напрямую (РКН) — запросы идут
    // через HTTP-прокси из TELEGRAM_PROXY (например http://127.0.0.1:10809).
    // java.net.http.HttpClient поддерживает только HTTP-прокси, не SOCKS.
    private final HttpClient http;
    private final SecureRandom random = new SecureRandom();
    private final Map<String, Pending> pending = new ConcurrentHashMap<>();
    private final AtomicLong updatesOffset = new AtomicLong(0);

    private Thread botThread;
    private volatile boolean running;
    private volatile String botUsername;

    public record Profile(long id, String username, String displayName, byte[] photo, String photoExtension) {
    }

    public record Start(String link, String state, Instant expiresAt) {
    }

    public record Poll(boolean ready, AuthService.AuthResult result) {
    }

    public TelegramLoginService(AppProperties properties, AuthService auth) {
        this.properties = properties;
        this.auth = auth;
        HttpClient.Builder builder = HttpClient.newBuilder()
                .connectTimeout(Duration.ofSeconds(10));
        String proxy = properties.telegramProxy();
        if (proxy != null && !proxy.isBlank()) {
            try {
                URI uri = URI.create(proxy);
                if (uri.getHost() != null && uri.getPort() > 0) {
                    builder.proxy(java.net.ProxySelector.of(
                            new java.net.InetSocketAddress(uri.getHost(), uri.getPort())));
                }
            } catch (Exception e) {
                // Некорректный TELEGRAM_PROXY — работаем напрямую.
            }
        }
        this.http = builder.build();
    }

    @PostConstruct
    public void startBotPolling() {
        log.info("telegram proxy configured: {}",
                properties.telegramProxy() == null || properties.telegramProxy().isBlank()
                        ? "(none, direct)" : properties.telegramProxy());
        if (!properties.telegramConfigured()) {
            return;
        }
        running = true;
        botThread = Thread.ofPlatform().name("telegram-login").daemon(true).start(this::runLoop);
    }

    @PreDestroy
    public void stopBotPolling() {
        running = false;
        if (botThread != null) {
            botThread.interrupt();
        }
    }

    public Start start() {
        if (!properties.telegramConfigured()) {
            throw new ApiException(org.springframework.http.HttpStatus.SERVICE_UNAVAILABLE,
                    "TELEGRAM_NOT_CONFIGURED",
                    "Вход через Telegram не настроен на сервере (нужен TELEGRAM_BOT_TOKEN)");
        }
        cleanup();
        String state = randomState();
        Instant expiresAt = Instant.now().plus(STATE_TTL);
        pending.put(state, new Pending(expiresAt));
        return new Start("https://t.me/" + botUsername() + "?start=" + state, state, expiresAt);
    }

    public Poll poll(String state, AuthService.SessionMeta meta) {
        Pending flow = state == null ? null : pending.get(state);
        if (flow == null) {
            throw telegramStateExpired();
        }
        if (flow.isExpired()) {
            pending.remove(state);
            throw telegramStateExpired();
        }
        if (flow.error != null) {
            pending.remove(state);
            throw new ApiException(org.springframework.http.HttpStatus.UNAUTHORIZED,
                    "TELEGRAM_AUTH_FAILED", flow.error);
        }
        if (flow.denied) {
            pending.remove(state);
            throw new ApiException(org.springframework.http.HttpStatus.UNAUTHORIZED,
                    "TELEGRAM_AUTH_FAILED", "Sign-in was declined in Telegram");
        }
        // OIDC-подтверждение: пока пользователь не нажал «Войти» на карточке — pending.
        if (flow.profile == null || !flow.confirmed) {
            return new Poll(false, null);
        }
        pending.remove(state);
        return new Poll(true, auth.loginWithTelegram(flow.profile, meta));
    }

    public boolean configured() {
        return properties.telegramConfigured();
    }

    // ---------- bot loop ----------

    private void runLoop() {
        String token = properties.telegramBotToken();
        try {
            // The bot username is needed to build the deep link.
            fetchBotUsername(token);
        } catch (Exception e) {
            // start() retries lazily; polling can continue regardless.
        }
        while (running) {
            try {
                String url = API + "/bot" + token + "/getUpdates?timeout=25"
                        + "&allowed_updates=%5B%22message%22%2C%22callback_query%22%5D";
                long offset = updatesOffset.get();
                if (offset > 0) {
                    url += "&offset=" + offset;
                }
                HttpResponse<String> response = http.send(
                        HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofSeconds(35)).GET().build(),
                        HttpResponse.BodyHandlers.ofString());
                if (response.statusCode() != 200) {
                    Thread.sleep(5000);
                    continue;
                }
                handleUpdates(response.body());
            } catch (InterruptedException e) {
                return;
            } catch (Exception e) {
                try {
                    Thread.sleep(5000);
                } catch (InterruptedException interrupted) {
                    return;
                }
            }
        }
    }

    private void handleUpdates(String body) {
        try {
            com.fasterxml.jackson.databind.JsonNode root =
                    new com.fasterxml.jackson.databind.ObjectMapper().readTree(body);
            com.fasterxml.jackson.databind.JsonNode updates = root.path("result");
            if (!updates.isArray()) {
                return;
            }
            for (com.fasterxml.jackson.databind.JsonNode update : updates) {
                updatesOffset.accumulateAndGet(update.path("update_id").asLong(0), (oldV, newV) -> Math.max(oldV, newV + 1));
                handleCallbackQuery(update.path("callback_query"));
                handleStartMessage(update.path("message"));
            }
        } catch (Exception ignored) {
            // Malformed chunk — the next poll continues from the stored offset.
        }
    }

    /** /start <state>: показываем OIDC-карточку подтверждения, вход завершает кнопка. */
    private void handleStartMessage(com.fasterxml.jackson.databind.JsonNode message) {
        if (message.isMissingNode()) {
            return;
        }
        String text = message.path("text").asText("");
        String payload = null;
        if (text.startsWith("/start")) {
            String rest = text.length() > 6 ? text.substring(6).trim() : "";
            if (!rest.isEmpty()) {
                payload = rest.split("\\s+")[0];
            }
        } else if (!text.isEmpty() && pending.containsKey(text.trim())) {
            // Some clients drop the command when opening a deep link.
            payload = text.trim();
        }
        if (payload == null) {
            return;
        }
        Pending flow = pending.get(payload);
        if (flow == null || flow.isExpired() || flow.profile != null || flow.confirmed || flow.denied) {
            return;
        }
        long chatId = message.path("chat").path("id").asLong(0);
        if (chatId == 0) {
            return;
        }
        flow.chatId = chatId;
        try {
            flow.profile = fetchProfile(message);
        } catch (Exception e) {
            flow.error = "Не удалось получить профиль Telegram: " + e.getMessage();
            return;
        }
        try {
            int messageId = sendLoginCard(flow, payload, chatId);
            flow.cardMessageId = messageId;
        } catch (Exception e) {
            flow.error = "Не удалось отправить карточку входа: " + e.getMessage();
        }
    }

    /** Нажатие на кнопки карточки: login:<state> подтверждает, cancel:<state> отклоняет. */
    private void handleCallbackQuery(com.fasterxml.jackson.databind.JsonNode callback) {
        if (callback.isMissingNode()) {
            return;
        }
        String data = callback.path("data").asText("");
        long fromId = callback.path("from").path("id").asLong(0);
        com.fasterxml.jackson.databind.JsonNode msg = callback.path("message");
        long chatId = msg.path("chat").path("id").asLong(0);
        int messageId = msg.path("message_id").asInt(0);
        String toast;
        boolean done;
        if (data.startsWith("login:")) {
            String state = data.substring("login:".length()).trim();
            Pending flow = pending.get(state);
            if (flow != null && !flow.isExpired() && !flow.denied && fromId != 0
                    && (flow.chatId == 0 || flow.chatId == chatId)) {
                flow.confirmed = true;
                toast = "Signed in — return to GoPing";
                done = true;
                try {
                    editCardConfirmed(chatId, messageId, flow);
                } catch (Exception ignored) {
                }
            } else {
                toast = "Link expired — start over in the app";
                done = false;
            }
        } else if (data.startsWith("cancel:")) {
            String state = data.substring("cancel:".length()).trim();
            Pending flow = pending.get(state);
            if (flow != null) {
                flow.denied = true;
                pending.remove(state);
            }
            toast = "Sign-in cancelled";
            done = true;
            try {
                editCard(chatId, messageId, "❌ Sign-in cancelled. You can close this chat.");
            } catch (Exception ignored) {
            }
        } else {
            return;
        }
        try {
            String body = json(Map.of("callback_query_id", callback.path("id").asText(""), "text", toast));
            http.send(HttpRequest.newBuilder(URI.create(API + "/bot" + properties.telegramBotToken()
                                    + "/answerCallbackQuery"))
                            .header("Content-Type", "application/json")
                            .timeout(Duration.ofSeconds(10))
                            .POST(HttpRequest.BodyPublishers.ofString(body))
                            .build(),
                    HttpResponse.BodyHandlers.discarding());
        } catch (Exception ignored) {
        }
    }

    /** Карточка подтверждения в стиле OIDC-консента. */
    private int sendLoginCard(Pending flow, String state, long chatId) throws Exception {
        Profile profile = flow.profile;
        String name = profile == null ? "" : profile.displayName();
        String username = profile != null ? profile.username() : null;
        StringBuilder text = new StringBuilder();
        text.append("\uD83D\uDD10 <b>GoPing</b> wants to sign in\n\n");
        text.append("<b>").append(escapeHtml(name.isEmpty() ? "Telegram account" : name)).append("</b>");
        if (username != null && !username.isBlank()) {
            text.append(" · @").append(escapeHtml(username));
        }
        text.append("\n\nDo you want to use this Telegram account to log in to <b>GoPing</b>?");
        text.append("\n\n<i>You can revoke this at any time by pressing Cancel.</i>");

        String keyboard = "{\"inline_keyboard\":[["
                + "{\"text\":\"✅  Sign in\",\"callback_data\":\"login:" + state + "\"}"
                + ",{\"text\":\"✖️  Cancel\",\"callback_data\":\"cancel:" + state + "\"}"
                + "]]}";
        String body = "{\"chat_id\":" + chatId
                + ",\"text\":" + jsonValue(text.toString())
                + ",\"parse_mode\":\"HTML\""
                + ",\"reply_markup\":" + keyboard + "}";
        HttpResponse<String> response = http.send(
                HttpRequest.newBuilder(URI.create(API + "/bot" + properties.telegramBotToken() + "/sendMessage"))
                        .header("Content-Type", "application/json")
                        .timeout(Duration.ofSeconds(10))
                        .POST(HttpRequest.BodyPublishers.ofString(body))
                        .build(),
                HttpResponse.BodyHandlers.ofString());
        if (response.statusCode() != 200) {
            throw new IllegalStateException("sendMessage HTTP " + response.statusCode());
        }
        com.fasterxml.jackson.databind.JsonNode root =
                new com.fasterxml.jackson.databind.ObjectMapper().readTree(response.body());
        return root.path("result").path("message_id").asInt(0);
    }

    private void editCardConfirmed(long chatId, int messageId, Pending flow) throws Exception {
        Profile profile = flow.profile;
        String who = profile == null ? "" : profile.displayName();
        editCard(chatId, messageId, "\uD83D\uDFE2 <b>Signed in</b>\n\nWelcome, <b>" + escapeHtml(who)
                + "</b>! You can return to the GoPing app now.");
    }

    private void editCard(long chatId, int messageId, String html) throws Exception {
        String body = "{\"chat_id\":" + chatId
                + ",\"message_id\":" + messageId
                + ",\"text\":" + jsonValue(html)
                + ",\"parse_mode\":\"HTML\"}";
        http.send(HttpRequest.newBuilder(URI.create(API + "/bot" + properties.telegramBotToken() + "/editMessageText"))
                        .header("Content-Type", "application/json")
                        .timeout(Duration.ofSeconds(10))
                        .POST(HttpRequest.BodyPublishers.ofString(body))
                        .build(),
                HttpResponse.BodyHandlers.discarding());
    }

    private static String jsonValue(String s) {
        try {
            return new com.fasterxml.jackson.databind.ObjectMapper().writeValueAsString(s);
        } catch (Exception e) {
            return "\"\"";
        }
    }

    private static String escapeHtml(String s) {
        return s == null ? "" : s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;");
    }

    private String json(Object value) {
        try {
            return new com.fasterxml.jackson.databind.ObjectMapper().writeValueAsString(value);
        } catch (Exception e) {
            return "{}";
        }
    }

    private Profile fetchProfile(com.fasterxml.jackson.databind.JsonNode message) throws Exception {
        com.fasterxml.jackson.databind.JsonNode from = message.path("from");
        if (from.isMissingNode()) {
            from = message.path("chat");
        }
        long id = from.path("id").asLong(0);
        if (id == 0) {
            throw new IllegalStateException("no user id");
        }
        String username = from.path("username").asText(null);
        String first = from.path("first_name").asText("");
        String last = from.path("last_name").asText("");
        String displayName = (first + " " + last).trim();
        if (displayName.isEmpty()) {
            displayName = username != null ? username : ("tg" + id);
        }

        byte[] photo = null;
        String photoExt = ".jpg";
        try {
            String fileId = latestPhotoFileId(id);
            if (fileId != null && !fileId.isBlank()) {
                String filePath = telegramFileIdPath(fileId);
                if (filePath != null && !filePath.isBlank()) {
                    photo = telegramDownload(filePath);
                    int dot = filePath.lastIndexOf('.');
                    if (dot >= 0 && dot < filePath.length() - 1) {
                        photoExt = filePath.substring(dot);
                    }
                }
            }
        } catch (Exception ignored) {
            // Avatar is optional; login continues without it.
        }
        return new Profile(id, username, displayName, photo, photoExt);
    }

    private String latestPhotoFileId(long userId) throws Exception {
        String url = API + "/bot" + properties.telegramBotToken()
                + "/getUserProfilePhotos?user_id=" + userId + "&limit=1";
        HttpResponse<String> response = http.send(
                HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofSeconds(10)).GET().build(),
                HttpResponse.BodyHandlers.ofString());
        com.fasterxml.jackson.databind.JsonNode root =
                new com.fasterxml.jackson.databind.ObjectMapper().readTree(response.body());
        com.fasterxml.jackson.databind.JsonNode sizes = root.path("result").path("photos").path(0);
        if (!sizes.isArray() || sizes.isEmpty()) {
            return null;
        }
        // The last entry is the largest size.
        String fileId = sizes.get(sizes.size() - 1).path("file_id").asText("");
        return fileId.isBlank() ? null : fileId;
    }

    private String telegramFileIdPath(String fileId) throws Exception {
        String url = API + "/bot" + properties.telegramBotToken() + "/getFile?file_id="
                + java.net.URLEncoder.encode(fileId, java.nio.charset.StandardCharsets.UTF_8);
        HttpResponse<String> response = http.send(
                HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofSeconds(10)).GET().build(),
                HttpResponse.BodyHandlers.ofString());
        com.fasterxml.jackson.databind.JsonNode root =
                new com.fasterxml.jackson.databind.ObjectMapper().readTree(response.body());
        return root.path("result").path("file_path").asText(null);
    }

    private byte[] telegramDownload(String filePath) throws Exception {
        String url = API + "/file/bot" + properties.telegramBotToken() + "/" + filePath;
        HttpResponse<byte[]> response = http.send(
                HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofSeconds(20)).GET().build(),
                HttpResponse.BodyHandlers.ofByteArray());
        return response.statusCode() == 200 ? response.body() : null;
    }

    private void fetchBotUsername(String token) throws Exception {
        String url = API + "/bot" + token + "/getMe";
        HttpResponse<String> response = http.send(
                HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofSeconds(10)).GET().build(),
                HttpResponse.BodyHandlers.ofString());
        com.fasterxml.jackson.databind.JsonNode root =
                new com.fasterxml.jackson.databind.ObjectMapper().readTree(response.body());
        String name = root.path("result").path("username").asText("");
        if (!name.isBlank()) {
            botUsername = name;
        }
    }

    private String botUsername() {
        String name = botUsername;
        if (name == null || name.isBlank()) {
            try {
                fetchBotUsername(properties.telegramBotToken());
                name = botUsername;
            } catch (Exception e) {
                throw new ApiException(org.springframework.http.HttpStatus.SERVICE_UNAVAILABLE,
                        "TELEGRAM_NOT_CONFIGURED",
                        "Не удалось получить имя бота Telegram: " + e.getMessage());
            }
        }
        if (name == null || name.isBlank()) {
            throw new ApiException(org.springframework.http.HttpStatus.SERVICE_UNAVAILABLE,
                    "TELEGRAM_NOT_CONFIGURED", "Токен бота Telegram недействителен");
        }
        return name;
    }

    private String randomState() {
        byte[] bytes = new byte[32];
        random.nextBytes(bytes);
        return java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }

    private void cleanup() {
        Instant now = Instant.now();
        pending.entrySet().removeIf(entry -> entry.getValue().expiresAt.isBefore(now));
    }

    private static ApiException telegramStateExpired() {
        return new ApiException(org.springframework.http.HttpStatus.UNAUTHORIZED,
                "TELEGRAM_STATE_EXPIRED",
                "Время ожидания входа через Telegram истекло — попробуйте снова");
    }

    private static final class Pending {
        private final Instant expiresAt;
        private volatile Profile profile;
        private volatile String error;
        // OIDC-подтверждение: вход завершается только после нажатия «Войти» на карточке.
        private volatile long chatId;
        private volatile int cardMessageId;
        private volatile boolean confirmed;
        private volatile boolean denied;

        private Pending(Instant expiresAt) {
            this.expiresAt = expiresAt;
        }

        private boolean isExpired() {
            return Instant.now().isAfter(expiresAt);
        }
    }
}
