package com.wisp.service.builtin;

import com.wisp.domain.Chat;
import com.wisp.domain.Message;
import com.wisp.domain.Session;
import com.wisp.domain.User;
import com.wisp.media.DefaultAvatarService;
import com.wisp.repository.ChatRepository;
import com.wisp.repository.SessionRepository;
import com.wisp.repository.UserRepository;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.service.BotMessagePayloadCodec;
import com.wisp.service.ChatService;
import com.wisp.service.MessageService;
import com.wisp.web.DtoMapper;
import com.wisp.web.dto.ApiDtos;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.context.annotation.Lazy;
import org.springframework.stereotype.Service;

import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.List;
import java.util.UUID;

/**
 * Built-in server-side bots. Besides the official security bot ({@code wisp_official})
 * there is a test bot ({@code wisp_test}) that greets on /start and on direct chat
 * launch and answers the built-in callbacks {@code wisp:time} and {@code wisp:weather}
 * with real responses, so the bot platform can be tried without an external bot process.
 */
@Service
public class BuiltinBotService {

    private static final Logger log = LoggerFactory.getLogger(BuiltinBotService.class);

    public static final String OFFICIAL_USERNAME = "wisp_official";
    public static final String TEST_BOT_USERNAME = "wisp_test";
    public static final String TEST_BOT_NICKNAME = "Wisp Test Bot";
    public static final String TEST_BOT_DESCRIPTION =
            "Built-in Wisp test bot: greets on /start and answers time/weather buttons.";

    public static final String CALLBACK_TIME = "wisp:time";
    public static final String CALLBACK_WEATHER = "wisp:weather";

    private static final DateTimeFormatter TIME_FORMAT = DateTimeFormatter
            .ofPattern("yyyy-MM-dd HH:mm:ss")
            .withZone(ZoneId.systemDefault());

    private static final List<ApiDtos.BotButtonDto> GREETING_BUTTONS = List.of(
            new ApiDtos.BotButtonDto("🕒 Время", CALLBACK_TIME, null, "primary"),
            new ApiDtos.BotButtonDto("🌤 Погода", CALLBACK_WEATHER, null, "secondary"));

    private static final String GREETING_TEXT =
            "Привет! Я встроенный тестовый бот Wisp 🤖\nВыберите действие:";

    private final UserRepository users;
    private final DefaultAvatarService avatars;
    private final ChatRepository chats;
    private final MessageService messages;
    private final DtoMapper mapper;
    private final RealtimeEvents realtime;
    private final WeatherProvider weather;
    private final SessionRepository sessions;
    private final Object lock = new Object();
    private volatile User testBot;

    public BuiltinBotService(UserRepository users,
                             DefaultAvatarService avatars,
                             ChatRepository chats,
                             MessageService messages,
                             DtoMapper mapper,
                             @Lazy RealtimeEvents realtime,
                             WeatherProvider weather,
                             SessionRepository sessions) {
        this.users = users;
        this.avatars = avatars;
        this.chats = chats;
        this.messages = messages;
        this.mapper = mapper;
        this.realtime = realtime;
        this.weather = weather;
        this.sessions = sessions;
    }

    public static boolean isSystemBotUsername(String username) {
        return OFFICIAL_USERNAME.equals(username);
    }

    /** The built-in test bot user, created lazily on first use (like the official bot). */
    public User testBot() {
        User cached = testBot;
        if (cached != null) {
            return cached;
        }
        synchronized (lock) {
            if (testBot != null) {
                return testBot;
            }
            User existing = users.findByUsername(TEST_BOT_USERNAME).orElse(null);
            if (existing == null) {
                Instant now = Instant.now();
                User created = new User(
                        UUID.randomUUID(), TEST_BOT_USERNAME, TEST_BOT_NICKNAME,
                        TEST_BOT_DESCRIPTION, null, null, null, null, null,
                        avatars.randomColor(), now, now);
                users.create(created);
                avatars.generateForUser(created);
                testBot = created;
                return created;
            }
            if (!TEST_BOT_NICKNAME.equals(existing.nickname())
                    || !TEST_BOT_DESCRIPTION.equals(existing.bio())) {
                existing = users.updateProfile(
                                existing.id(),
                                new UserRepository.ProfilePatch(TEST_BOT_NICKNAME, null, TEST_BOT_DESCRIPTION),
                                Instant.now())
                        .orElse(existing);
            }
            testBot = existing;
            return existing;
        }
    }

    /**
     * Called from {@link ChatService#createDirect} when a user launches a direct chat
     * with the test bot. Greets only when the chat has no history yet, so re-opening
     * an existing conversation does not spam the user.
     */
    public void maybeGreetOnLaunch(UUID userId, Chat chat) {
        if (chat == null || !ChatService.KIND_DIRECT.equals(chat.kind())) {
            return;
        }
        User bot = testBot();
        if (chat.peerUserId() == null || !bot.id().equals(chat.peerUserId()) || bot.id().equals(userId)) {
            return;
        }
        if (messages.latestForChat(chat.id(), userId) != null) {
            return;
        }
        sendGreeting(bot.id(), userId, chat.id());
    }

    /** Called from the chat message endpoint for user text messages; handles /start. */
    public void onUserText(UUID userId, UUID chatId, String text) {
        if (text == null || !"/start".equalsIgnoreCase(text.strip())) {
            return;
        }
        Chat chat = chats.findForUser(chatId, userId).orElse(null);
        if (chat == null || !ChatService.KIND_DIRECT.equals(chat.kind())) {
            return;
        }
        User bot = testBot();
        if (chat.peerUserId() == null || !bot.id().equals(chat.peerUserId())) {
            return;
        }
        sendGreeting(bot.id(), userId, chatId);
    }

    /** Called from the bot callback endpoint; the test bot answers its own buttons. */
    public void onCallback(UUID userId, Chat chat, String callbackData) {
        if (chat == null || chat.peerUserId() == null || callbackData == null) {
            return;
        }
        User bot = testBot();
        if (!bot.id().equals(chat.peerUserId())) {
            return;
        }
        switch (callbackData) {
            case CALLBACK_TIME -> sendText(bot.id(), userId, chat.id(), timeText());
            case CALLBACK_WEATHER -> sendText(bot.id(), userId, chat.id(), weatherText(userId));
            default -> {
                // Unknown built-in callback: leave delivery to the bot owner, no auto-response.
            }
        }
    }

    private void sendGreeting(UUID botId, UUID userId, UUID chatId) {
        sendPayload(botId, userId, chatId, GREETING_TEXT, GREETING_BUTTONS);
    }

    private void sendText(UUID botId, UUID userId, UUID chatId, String text) {
        try {
            Message message = messages.send(botId, chatId, text, null);
            realtime.messageCreated(chatId, mapper.message(message));
        } catch (RuntimeException e) {
            log.warn("Built-in bot failed to send text message to chat {}: {}", chatId, e.getMessage());
        }
    }

    private void sendPayload(UUID botId, UUID userId, UUID chatId, String text,
                             List<ApiDtos.BotButtonDto> buttons) {
        try {
            Message message = messages.storePayloadMessage(botId, chatId,
                    BotMessagePayloadCodec.encode(text, buttons), "bot");
            realtime.messageCreated(chatId, mapper.message(message));
        } catch (RuntimeException e) {
            log.warn("Built-in bot failed to send payload message to chat {}: {}", chatId, e.getMessage());
        }
    }

    public static String timeText() {
        return "Сейчас на сервере: " + TIME_FORMAT.format(Instant.now())
                + " (" + ZoneId.systemDefault() + ")";
    }

    public String weatherText(UUID userId) {
        String city = latestCity(userId);
        String summary = weather.current(city);
        if (summary == null || summary.isBlank()) {
            return "Погода сейчас недоступна: не удалось связаться с сервисом погоды. Попробуйте позже.";
        }
        return summary;
    }

    private String latestCity(UUID userId) {
        try {
            List<Session> active = sessions.findActiveByUserId(userId, Instant.now());
            for (Session session : active) {
                if (session.city() != null && !session.city().isBlank()) {
                    return session.city();
                }
            }
        } catch (RuntimeException e) {
            log.debug("Failed to resolve user city: {}", e.getMessage());
        }
        return "Moscow";
    }
}
