package com.wisp.service;

import com.wisp.domain.Chat;
import com.wisp.domain.Message;
import com.wisp.domain.User;
import com.wisp.domain.UserBot;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.repository.ChatRepository;
import com.wisp.repository.MessageRepository;
import com.wisp.repository.UserRepository;
import com.wisp.service.builtin.BuiltinBotService;
import com.wisp.web.DtoMapper;
import com.wisp.web.dto.ApiDtos;
import org.springframework.context.annotation.Lazy;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;

@Service
public class BotApiService {

    private final UserBotService bots;
    private final UserRepository users;
    private final ChatService chats;
    private final MessageService messages;
    private final ChatRepository chatRepository;
    private final MessageRepository messageRepository;
    private final DtoMapper mapper;
    private final BuiltinBotService builtinBots;
    private final RealtimeEvents realtime;

    public BotApiService(UserBotService bots,
                         UserRepository users,
                         ChatService chats,
                         MessageService messages,
                         ChatRepository chatRepository,
                         MessageRepository messageRepository,
                         DtoMapper mapper,
                         BuiltinBotService builtinBots,
                         @Lazy RealtimeEvents realtime) {
        this.bots = bots;
        this.users = users;
        this.chats = chats;
        this.messages = messages;
        this.chatRepository = chatRepository;
        this.messageRepository = messageRepository;
        this.mapper = mapper;
        this.builtinBots = builtinBots;
        this.realtime = realtime;
    }

    @Transactional
    public ApiDtos.MessageDto send(UUID botId, String apiKey, UUID targetUserId, String text,
                                   List<ApiDtos.BotButtonDto> buttons) {
        UserBot bot = bots.authenticate(botId, apiKey);
        return sendFromUser(bot.botUserId(), targetUserId, text, validateButtons(buttons));
    }

    @Transactional
    public ApiDtos.MessageDto sendFromUser(UUID senderId, UUID targetUserId, String text) {
        return sendFromUser(senderId, targetUserId, text, List.of());
    }

    private ApiDtos.MessageDto sendFromUser(UUID senderId, UUID targetUserId, String text,
                                            List<ApiDtos.BotButtonDto> buttons) {
        User sender = users.findById(senderId).orElseThrow(ApiException::notFound);
        User target = users.findById(targetUserId).orElseThrow(ApiException::notFound);
        if (sender.id().equals(target.id())) {
            throw new ValidationException(Map.of("userId", "нельзя отправить сообщение самому себе"));
        }

        ChatService.EnrichedChat chat = chats.createDirect(sender.id(), target.username());
        Message message;
        if (buttons.isEmpty()) {
            message = messages.send(sender.id(), chat.chat().id(), text, null);
        } else {
            String safeText = botText(text);
            message = messages.storePayloadMessage(sender.id(), chat.chat().id(),
                    BotMessagePayloadCodec.encode(safeText, buttons), "bot");
        }
        ApiDtos.MessageDto dto = mapper.message(message);
        realtime.messageCreated(chat.chat().id(), dto);
        return dto;
    }

    @Transactional
    public ApiDtos.MessageDto callback(UUID userId, UUID botUserId, UUID messageId, String rawCallbackData) {
        java.util.Optional<UserBot> bot = bots.findOptionalByBotUserId(botUserId);
        String callbackData = optionalButtonValue(rawCallbackData, 500, "callbackData");
        if (callbackData == null) {
            throw new ValidationException(Map.of("callbackData", "callbackData must not be empty"));
        }
        Chat chat = chatRepository.findDirectBetween(userId, botUserId, ChatService.KIND_DIRECT)
                .orElseThrow(ApiException::notFound);
        MessageRepository.EncryptedMessage source = messageRepository.findById(messageId)
                .orElseThrow(ApiException::notFound);
        if (!source.chatId().equals(chat.id()) || !source.senderId().equals(botUserId)) {
            throw ApiException.notFound();
        }
        // Resolve the pressed button's label from the original bot message so clients
        // can render a human-readable text instead of raw callback data or JSON.
        String label = resolveButtonLabel(source, userId, callbackData);
        Message message = messages.storePayloadMessage(userId, chat.id(),
                BotMessagePayloadCodec.encodeCallback(messageId.toString(), callbackData, label), "bot_callback");
        ApiDtos.MessageDto dto = mapper.message(message);
        realtime.messageCreated(chat.id(), dto);
        builtinBots.onCallback(userId, chat, callbackData);
        bot.ifPresent(value -> handleGenericCallback(userId, chat, value, callbackData, label));
        return dto;
    }

    /** Handles /start for user-created bots with their configured greeting and capabilities. */
    public void handleUserText(UUID userId, UUID chatId, String text) {
        if (text == null || !"/start".equalsIgnoreCase(text.strip())) return;
        Chat chat = chatRepository.findForUser(chatId, userId).orElse(null);
        if (chat == null || !ChatService.KIND_DIRECT.equals(chat.kind()) || chat.peerUserId() == null) return;
        bots.findOptionalByBotUserId(chat.peerUserId()).ifPresent(bot -> {
            String greeting = bot.greeting() == null || bot.greeting().isBlank()
                    ? "Привет! Я " + bot.name() + ". Выберите действие:" : bot.greeting();
            sendFromUser(bot.botUserId(), userId, greeting, buttonsFor(bot));
        });
    }

    private void handleGenericCallback(UUID userId, Chat chat, UserBot bot,
                                       String callbackData, String label) {
        if (hasCapability(bot, "time") && BuiltinBotService.CALLBACK_TIME.equals(callbackData)) {
            sendFromUser(bot.botUserId(), userId, BuiltinBotService.timeText(), List.of());
        } else if (hasCapability(bot, "weather") && BuiltinBotService.CALLBACK_WEATHER.equals(callbackData)) {
            sendFromUser(bot.botUserId(), userId, builtinBots.weatherText(userId), List.of());
        } else if (hasCapability(bot, "echo") && label != null && !label.isBlank()) {
            sendFromUser(bot.botUserId(), userId, "Вы нажали: " + label, List.of());
        }
    }

    private static List<ApiDtos.BotButtonDto> buttonsFor(UserBot bot) {
        List<ApiDtos.BotButtonDto> result = new ArrayList<>();
        if (hasCapability(bot, "time")) {
            result.add(new ApiDtos.BotButtonDto("Показать время", BuiltinBotService.CALLBACK_TIME, null, "primary"));
        }
        if (hasCapability(bot, "weather")) {
            result.add(new ApiDtos.BotButtonDto("Погода", BuiltinBotService.CALLBACK_WEATHER, null, "secondary"));
        }
        return List.copyOf(result);
    }

    private static boolean hasCapability(UserBot bot, String capability) {
        return bot.capabilities() != null
                && java.util.Arrays.asList(bot.capabilities().toLowerCase(java.util.Locale.ROOT).split("[,;\\s]+"))
                .contains(capability);
    }

    /** Finds the text of the button whose callbackData matches, or null when unknown. */
    private String resolveButtonLabel(MessageRepository.EncryptedMessage source, UUID viewerId,
                                      String callbackData) {
        if (!"bot".equals(source.kind())) {
            return null;
        }
        Message decrypted = messages.findDecrypted(source.id(), viewerId).orElse(null);
        if (decrypted == null) {
            return null;
        }
        var payload = BotMessagePayloadCodec.tryDecode(decrypted.text()).orElse(null);
        if (payload == null || payload.buttons() == null) {
            return null;
        }
        for (ApiDtos.BotButtonDto button : payload.buttons()) {
            if (button != null && callbackData.equals(button.callbackData())) {
                return button.text();
            }
        }
        return null;
    }

    private static List<ApiDtos.BotButtonDto> validateButtons(List<ApiDtos.BotButtonDto> rawButtons) {
        if (rawButtons == null || rawButtons.isEmpty()) return List.of();
        if (rawButtons.size() > 10) {
            throw new ValidationException(Map.of("buttons", "не больше 10 кнопок"));
        }
        List<ApiDtos.BotButtonDto> result = new ArrayList<>(rawButtons.size());
        for (ApiDtos.BotButtonDto raw : rawButtons) {
            if (raw == null) throw new ValidationException(Map.of("buttons", "некорректная кнопка"));
            String text = requiredButtonText(raw.text());
            String callbackData = optionalButtonValue(raw.callbackData(), 500, "callbackData");
            String url = optionalButtonValue(raw.url(), 500, "url");
            if (callbackData == null && url == null) {
                throw new ValidationException(Map.of("buttons", "укажите callbackData или url"));
            }
            if (url != null && !url.startsWith("http://") && !url.startsWith("https://")) {
                throw new ValidationException(Map.of("buttons", "url должен начинаться с http:// или https://"));
            }
            String style = raw.style() == null || raw.style().isBlank()
                    ? "secondary" : raw.style().strip().toLowerCase(java.util.Locale.ROOT);
            if (!java.util.Set.of("primary", "secondary", "danger").contains(style)) {
                throw new ValidationException(Map.of("buttons", "некорректный стиль кнопки"));
            }
            result.add(new ApiDtos.BotButtonDto(text, callbackData, url, style));
        }
        return List.copyOf(result);
    }

    private static String botText(String raw) {
        if (raw == null || raw.isBlank()) {
            throw new ValidationException(Map.of("text", "текст сообщения не может быть пустым"));
        }
        String text = raw.strip();
        if (text.codePointCount(0, text.length()) > 4000 || text.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of("text", "некорректный текст сообщения"));
        }
        return text;
    }

    private static String requiredButtonText(String raw) {
        if (raw == null || raw.isBlank()) {
            throw new ValidationException(Map.of("buttons", "у кнопки должен быть текст"));
        }
        return optionalButtonValue(raw, 100, "text");
    }

    private static String optionalButtonValue(String raw, int maxLength, String field) {
        if (raw == null || raw.isBlank()) return null;
        String value = raw.strip();
        if (value.codePointCount(0, value.length()) > maxLength
                || value.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of(field, "некорректное значение"));
        }
        return value;
    }

    @Transactional(readOnly = true)
    public List<ApiDtos.MessageDto> messages(UUID botId, String apiKey, int limit) {
        UserBot bot = bots.authenticate(botId, apiKey);
        int safeLimit = Math.max(1, Math.min(limit, 100));
        List<ApiDtos.MessageDto> result = new ArrayList<>();
        for (Chat chat : chatRepository.listForUser(bot.botUserId(), 100)) {
            if (!ChatService.KIND_DIRECT.equals(chat.kind())) {
                continue;
            }
            for (Message message : messages.list(bot.botUserId(), chat.id(), safeLimit)) {
                result.add(mapper.message(message));
                if (result.size() >= 100) {
                    return result;
                }
            }
        }
        return result;
    }
}
