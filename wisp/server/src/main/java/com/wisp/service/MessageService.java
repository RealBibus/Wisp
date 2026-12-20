package com.wisp.service;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.wisp.config.DeletePolicy;
import com.wisp.config.LiveLimits;
import com.wisp.crypto.MessageCipher;
import com.wisp.domain.Message;
import com.wisp.domain.User;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.media.MediaStore;
import com.wisp.repository.ChatRepository;
import com.wisp.repository.MessageRepository;
import com.wisp.repository.UserRepository;
import com.wisp.util.TextUtils;
import com.wisp.web.dto.ApiDtos;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.io.IOException;
import java.time.Instant;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.UUID;






@Service
public class MessageService {

    private static final Logger log = LoggerFactory.getLogger(MessageService.class);
    private static final String DAMAGED_TEXT = "[сообщение повреждено: не удалось проверить подпись]";
    private static final ObjectMapper JSON = new ObjectMapper();
    private static final Set<String> MEDIA_KINDS = Set.of("photo", "video", "file");

    public static final String ALGORITHM_IGNIS = "ignis-v1";
    public static final String ALGORITHM_PLAIN = "plain";
    /** At-rest algorithm for cloud-chat messages: GOST R 34.12-2015 Kuznyechik CTR + HMAC-SHA-256. */
    public static final String ALGORITHM_GOST = "GOST34.12-2015/KUZNYECHIK/CTR";
    private static final int MAX_ENVELOPE_LENGTH = 12000;
    private static final Set<String> IGNIS_KINDS = Set.of("text", "ignis");

    private final ChatRepository chats;
    private final MessageRepository messages;
    private final UserRepository users;
    private final ChatKeysService chatKeys;
    private final MessageCipher messageCipher;
    private final DeletePolicy deletePolicy;
    private final Validation validation;
    private final LiveLimits limits;

    public MessageService(ChatRepository chats,
                          MessageRepository messages,
                          UserRepository users,
                          ChatKeysService chatKeys,
                          MessageCipher messageCipher,
                          DeletePolicy deletePolicy,
                          Validation validation,
                          LiveLimits limits) {
        this.chats = chats;
        this.messages = messages;
        this.users = users;
        this.chatKeys = chatKeys;
        this.messageCipher = messageCipher;
        this.deletePolicy = deletePolicy;
        this.validation = validation;
        this.limits = limits;
    }

    public Message send(UUID userId, UUID chatId, String rawText, String rawReplyToId) {
        return send(userId, chatId, rawText, rawReplyToId, null, null, null, null);
    }

    public Message send(UUID userId, UUID chatId, String rawText, String rawReplyToId,
                        String rawAlgorithm, String rawKind, String forwardedFrom, String forwardedPreview) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }

        String kind;
        String algorithm;
        String text;
        if (ALGORITHM_IGNIS.equals(rawAlgorithm)) {
            // Ignis-конверты принимаются только в секретных чатах (клиент↔клиент E2EE).
            String chatKind = chats.findChatKind(chatId);
            if (!ChatService.KIND_SECRET.equals(chatKind)) {
                throw new ApiException(HttpStatus.BAD_REQUEST, "IGNIS_NOT_ALLOWED",
                        "Сквозное шифрование доступно только в секретных чатах");
            }
            // Сообщение уже зашифровано клиентом (Ignis): сервер хранит его как непрозрачный конверт.
            algorithm = ALGORITHM_IGNIS;
            kind = IGNIS_KINDS.contains(rawKind) ? rawKind : "text";
            if (rawText == null || rawText.isBlank()) {
                throw new ValidationException(Map.of("text", "сообщение не может быть пустым"));
            }
            text = rawText.strip();
            if (text.length() > MAX_ENVELOPE_LENGTH) {
                throw new ValidationException(Map.of("text", "сообщение слишком большое"));
            }
        } else {
            algorithm = ALGORITHM_PLAIN;
            kind = "text";
            Validation.Checked checked = validation.message(rawText);
            if (checked.hasError()) {
                throw new ValidationException(Map.of("text", checked.error()));
            }
            text = checked.value();
        }

        UUID replyToId = null;
        if (rawReplyToId != null && !rawReplyToId.isBlank()) {
            try {
                replyToId = UUID.fromString(rawReplyToId.trim());
            } catch (IllegalArgumentException e) {
                throw new ValidationException(Map.of("replyToId", "некорректный идентификатор"));
            }
            MessageRepository.EncryptedMessage reply = messages.findById(replyToId)
                    .orElseThrow(() -> new ValidationException(Map.of("replyToId", "сообщение не найдено")));
            if (!reply.chatId().equals(chatId)) {
                throw new ValidationException(Map.of("replyToId", "ответ только внутри этого чата"));
            }
        }

        String safeForwardedFrom = forwardedFrom == null ? null : forwardedFrom.strip();
        if (safeForwardedFrom != null && safeForwardedFrom.isEmpty()) {
            safeForwardedFrom = null;
        }
        String safeForwardedPreview = forwardedPreview == null ? null : forwardedPreview.strip();
        if (safeForwardedPreview != null) {
            safeForwardedPreview = TextUtils.truncate(safeForwardedPreview, 300);
        }

        return storeMessage(userId, chatId, text, algorithm, kind, createdNow(), replyToId,
                safeForwardedFrom, safeForwardedPreview);
    }


    public Message sendCallLog(UUID chatId, UUID actorUserId, String callStatus, long durationSec) {
        if (!chats.isMember(chatId, actorUserId)) {
            throw ApiException.notFound();
        }
        String safeStatus = switch (callStatus == null ? "" : callStatus) {
            case "ended", "missed", "declined", "cancelled" -> callStatus;
            default -> "ended";
        };
        long safeDuration = Math.max(0, durationSec);
        String payload = "{\"status\":\"" + safeStatus + "\",\"durationSec\":" + safeDuration + "}";
        return storeMessage(actorUserId, chatId, payload, ALGORITHM_PLAIN, "call", createdNow(), null);
    }


    public Message sendVoice(UUID userId, UUID chatId, String voicePath, int durationSec, String rawReplyToId) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        if (voicePath == null || voicePath.isBlank()) {
            throw new ValidationException(Map.of("audio", "Голосовое сообщение пустое"));
        }
        UUID replyToId = null;
        if (rawReplyToId != null && !rawReplyToId.isBlank()) {
            try {
                replyToId = UUID.fromString(rawReplyToId.trim());
            } catch (IllegalArgumentException e) {
                throw new ValidationException(Map.of("replyToId", "некорректный идентификатор"));
            }
            MessageRepository.EncryptedMessage reply = messages.findById(replyToId)
                    .orElseThrow(() -> new ValidationException(Map.of("replyToId", "сообщение не найдено")));
            if (!reply.chatId().equals(chatId)) {
                throw new ValidationException(Map.of("replyToId", "ответ только внутри этого чата"));
            }
        }
        int safeDuration = Math.max(0, Math.min(durationSec, limits.get().maxVoiceSeconds()));
        String safePath = voicePath.replace("\\", "/");
        String payload = "{\"path\":\"" + safePath.replace("\"", "") + "\",\"durationSec\":" + safeDuration + "}";
        return storeMessage(userId, chatId, payload, ALGORITHM_PLAIN, "voice", createdNow(), replyToId);
    }


    public Message sendMedia(UUID userId, UUID chatId, String kind, MediaStore.StoredMedia media) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        String safeKind = kind == null ? "" : kind.toLowerCase(Locale.ROOT);
        if (!MEDIA_KINDS.contains(safeKind)) {
            throw new ValidationException(Map.of("kind", "kind must be photo, video or file"));
        }
        Map<String, Object> payload = new LinkedHashMap<>();
        payload.put("url", media.path());
        payload.put("fileName", media.fileName());
        payload.put("sizeBytes", media.sizeBytes());
        payload.put("mime", media.mime());
        try {
            return storeMessage(userId, chatId, JSON.writeValueAsString(payload), ALGORITHM_PLAIN, safeKind, createdNow(), null);
        } catch (IOException e) {
            throw new IllegalStateException("failed to build media payload", e);
        }
    }


    public Message storePayloadMessage(UUID userId, UUID chatId, String payload, String kind) {
        return storeMessage(userId, chatId, payload, ALGORITHM_PLAIN, kind, createdNow(), null);
    }

    @Transactional
    public Message edit(UUID userId, UUID chatId, UUID messageId, String rawText) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        MessageRepository.EncryptedMessage stored = messages.findById(messageId)
                .orElseThrow(ApiException::notFound);
        if (!stored.chatId().equals(chatId)) {
            throw ApiException.notFound();
        }
        if (!stored.senderId().equals(userId)) {
            throw new ApiException(HttpStatus.FORBIDDEN, "FORBIDDEN", "Редактировать можно только свои сообщения");
        }
        if (!"text".equals(stored.kind())) {
            throw new ValidationException(Map.of("message", "Редактировать можно только текстовые сообщения"));
        }

        String newText;
        if (ALGORITHM_IGNIS.equals(stored.algorithm())) {
            // Клиент присылает новый Ignis-конверт вместо открытого текста.
            if (rawText == null || rawText.isBlank()) {
                throw new ValidationException(Map.of("text", "сообщение не может быть пустым"));
            }
            newText = rawText.strip();
            if (newText.length() > MAX_ENVELOPE_LENGTH) {
                throw new ValidationException(Map.of("text", "сообщение слишком большое"));
            }
        } else {
            Validation.Checked checked = validation.message(rawText);
            if (checked.hasError()) {
                throw new ValidationException(Map.of("text", checked.error()));
            }
            newText = checked.value();
        }

        Instant editedAt = Instant.now();
        if (ALGORITHM_GOST.equals(stored.algorithm())) {
            MessageCipher.Sealed sealed = messageCipher.seal(newText);
            messages.updateContent(messageId,
                    Base64.getEncoder().encodeToString(sealed.ciphertext()),
                    Base64.getEncoder().encodeToString(sealed.nonce()),
                    Base64.getEncoder().encodeToString(sealed.mac()),
                    editedAt);
        } else {
            // Ignis-конверты и legacy-записи: at-rest слой ChatKey чата.
            messages.updateContent(messageId, chatKeys.seal(stored.chatId(), newText), "", "", editedAt);
        }
        return messages.findById(messageId)
                .map(m -> decrypt(m, userId, null))
                .orElseThrow(ApiException::notFound);
    }

    @Transactional
    public Message forward(UUID userId, UUID targetChatId, UUID fromChatId, UUID messageId) {
        if (!chats.isMember(targetChatId, userId)) {
            throw ApiException.notFound();
        }
        if (!chats.isMember(fromChatId, userId)) {
            throw ApiException.notFound();
        }
        MessageRepository.EncryptedMessage stored = messages.findById(messageId)
                .orElseThrow(ApiException::notFound);
        if (!stored.chatId().equals(fromChatId)) {
            throw ApiException.notFound();
        }

        if (ALGORITHM_IGNIS.equals(stored.algorithm())) {
            // Ignis-сообщения пересылаются клиентом: он сам расшифровывает
            // и отправляет заново зашифрованную копию в целевой чат.
            throw new ApiException(HttpStatus.BAD_REQUEST, "IGNIS_FORWARD",
                    "Зашифрованные сообщения пересылаются клиентом");
        }

        // Расшифровываем at-rest слой исходного чата; в целевой чат сообщение
        // запишется заново, зашифрованное ключом этого чата (storeMessage).
        String originalText = openText(stored.chatId(), stored.algorithm(),
                stored.ciphertext(), stored.nonce(), stored.mac());
        if (DAMAGED_TEXT.equals(originalText)) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "MESSAGE_DAMAGED", "Нельзя переслать повреждённое сообщение");
        }

        String forwardedNick = stored.senderNickname() == null ? "" : stored.senderNickname();
        String preview = TextUtils.truncate(forwardPreview(stored.kind(), originalText), 300);

        return storeMessage(userId, targetChatId, originalText, ALGORITHM_PLAIN, stored.kind(), createdNow(), null, forwardedNick, preview);
    }


    private static String forwardPreview(String kind, String originalText) {
        String safeKind = kind == null ? "" : kind;
        return switch (safeKind) {
            case "voice" -> "Voice message";
            case "photo" -> "Photo";
            case "video" -> "Video";
            case "file" -> "File";
            case "call" -> callPreview(originalText);
            case "poll" -> pollPreview(originalText);
            case "bot" -> botPreview(originalText);
            case "bot_callback" -> callbackPreview(originalText);
            default -> originalText;
        };
    }

    private static String callPreview(String originalText) {
        String status = "";
        try {
            JsonNode node = JSON.readTree(originalText);
            status = node.path("status").asText("");
        } catch (Exception ignored) {

        }
        return switch (status) {
            case "missed", "declined", "cancelled" -> "Missed call";
            default -> "Voice call";
        };
    }

    private static String botPreview(String originalText) {
        return BotMessagePayloadCodec.tryDecode(originalText)
                .map(BotMessagePayloadCodec::botText)
                .orElse(BotMessagePayloadCodec.GENERIC_BOT_TEXT);
    }

    private static String callbackPreview(String originalText) {
        return BotMessagePayloadCodec.callbackLabel(BotMessagePayloadCodec.decodeCallback(originalText));
    }

    private static String pollPreview(String originalText) {
        String question = "";
        try {
            JsonNode node = JSON.readTree(originalText);
            question = node.path("question").asText("").strip();
        } catch (Exception ignored) {

        }
        return question.isEmpty() ? "Poll" : "Poll: " + question;
    }

    private Message storeMessage(UUID userId, UUID chatId, String text, String algorithm, String kind,
                                 Instant createdAt, UUID replyToId) {
        return storeMessage(userId, chatId, text, algorithm, kind, createdAt, replyToId, null, null);
    }

    /**
     * Сохраняет сообщение как есть: для Ignis это base64-конверт от клиента
     * (at-rest слой ChatKey чата), для остальных cloud-сообщений — ГОСТ-шифрование
     * (Kuznyechik CTR + HMAC-SHA-256) с base64-полями ciphertext/nonce/mac.
     */
    private Message storeMessage(UUID userId, UUID chatId, String text, String algorithm, String kind,
                                 Instant createdAt, UUID replyToId,
                                 String forwardedFromSenderNickname, String forwardedFromText) {
        UUID id = UUID.randomUUID();
        String ciphertext;
        String nonce = "";
        String mac = "";
        String storedAlgorithm = algorithm;
        if (ALGORITHM_IGNIS.equals(algorithm)) {
            // Secret-чаты: сообщение уже зашифровано клиентом (Ignis), сервер хранит
            // дополнительный at-rest слой ChatKey поверх конверта.
            ciphertext = chatKeys.seal(chatId, text);
        } else {
            MessageCipher.Sealed sealed = messageCipher.seal(text);
            ciphertext = Base64.getEncoder().encodeToString(sealed.ciphertext());
            nonce = Base64.getEncoder().encodeToString(sealed.nonce());
            mac = Base64.getEncoder().encodeToString(sealed.mac());
            storedAlgorithm = ALGORITHM_GOST;
        }
        messages.insert(
                id,
                chatId,
                userId,
                ciphertext,
                nonce,
                mac,
                storedAlgorithm,
                kind,
                createdAt,
                replyToId,
                forwardedFromSenderNickname,
                forwardedFromText
        );
        return messages.findById(id)
                .map(stored -> decrypt(stored, userId, null))
                .orElseThrow(ApiException::notFound);
    }

    private static Instant createdNow() {
        return Instant.now();
    }

    public List<Message> list(UUID userId, UUID chatId, int limit) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }

        int safeLimit = Math.max(1, Math.min(limit, 100));
        Map<UUID, String> pinScopes = messages.pinScopes(chatId, userId);
        return messages.listForChat(chatId, userId, safeLimit).stream()
                .map(stored -> decrypt(stored, userId, pinScopes.get(stored.id())))
                .toList();
    }


    public List<Message> pinned(UUID userId, UUID chatId) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        Map<UUID, String> pinScopes = messages.pinScopes(chatId, userId);
        return messages.pinnedForChat(chatId, userId).stream()
                .map(stored -> decrypt(stored, userId, pinScopes.get(stored.id())))
                .toList();
    }


    public Message latestForChat(UUID chatId, UUID viewerId) {
        return messages.findLatestForChat(chatId, viewerId)
                .map(stored -> decrypt(stored, viewerId, null))
                .orElse(null);
    }

    /** Decrypts a single stored message for internal use (e.g. resolving bot button labels). */
    public Optional<Message> findDecrypted(UUID messageId, UUID viewerId) {
        return messages.findById(messageId).map(stored -> decrypt(stored, viewerId, null));
    }

    @Transactional
    public DeleteResult delete(UUID userId, UUID chatId, UUID messageId, boolean forEveryone) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        MessageRepository.EncryptedMessage stored = messages.findById(messageId)
                .orElseThrow(ApiException::notFound);
        if (!stored.chatId().equals(chatId)) {
            throw ApiException.notFound();
        }
        if (!stored.senderId().equals(userId) && !deletePolicy.isAllowDeleteOthers()) {
            throw new ApiException(HttpStatus.FORBIDDEN, "DELETE_OTHERS_DISABLED",
                    "Удаление чужих сообщений отключено на сервере");
        }

        if (forEveryone) {
            messages.delete(messageId);
            return new DeleteResult(true, null);
        }

        messages.hide(userId, messageId, Instant.now());
        return new DeleteResult(false, userId);
    }


    @Transactional
    public PinResult setPin(UUID userId, UUID chatId, UUID messageId, String scope, boolean pinned) {
        if (!"me".equals(scope) && !"chat".equals(scope)) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_PIN_SCOPE",
                    "Некорректная область закрепления");
        }
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        MessageRepository.EncryptedMessage stored = messages.findById(messageId)
                .orElseThrow(ApiException::notFound);
        if (!stored.chatId().equals(chatId)) {
            throw ApiException.notFound();
        }

        if (pinned) {
            messages.pin(userId, messageId, scope, Instant.now());
        } else {
            messages.unpin(userId, messageId, scope);
        }
        return new PinResult(messageId, scope, userId, pinned);
    }


    public int unreadCount(UUID chatId, UUID viewerId) {
        return messages.unreadCount(chatId, viewerId);
    }

    public ReadResult markRead(UUID userId, UUID chatId) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        Message latest = latestForChat(chatId, userId);
        Instant at = Instant.now();
        UUID lastId = latest == null ? null : latest.id();
        messages.upsertRead(chatId, userId, lastId, at);
        return new ReadResult(lastId, at);
    }

    private Message decrypt(MessageRepository.EncryptedMessage stored, UUID viewerId, String pinScope) {
        // ГОСТ-записи открываем MessageCipher'ом; legacy plain/ignis-v1 — через ChatKey
        // (для Ignis-конвертов получаем сам конверт).
        String text = openText(stored.chatId(), stored.algorithm(),
                stored.ciphertext(), stored.nonce(), stored.mac());

        String replyText = null;
        if (stored.replyToId() != null
                && stored.replyCiphertext() != null
                && !stored.replyCiphertext().isBlank()) {
            if (ALGORITHM_IGNIS.equals(stored.replyAlgorithm())) {
                // Ignis-конверт нельзя показать как превью: клиент расшифрует сам по replyToId.
                replyText = null;
            } else {
                replyText = openText(stored.chatId(), stored.replyAlgorithm(),
                        stored.replyCiphertext(), stored.replyNonce(), stored.replyMac());
                if ("bot".equals(stored.replyKind())) {
                    // Bot payloads are JSON: show the decoded text, never the raw payload.
                    replyText = BotMessagePayloadCodec.tryDecode(replyText)
                            .map(BotMessagePayloadCodec::botText)
                            .orElse(BotMessagePayloadCodec.GENERIC_BOT_TEXT);
                } else if ("bot_callback".equals(stored.replyKind())) {
                    replyText = BotMessagePayloadCodec.callbackLabel(
                            BotMessagePayloadCodec.decodeCallback(replyText));
                }
                replyText = TextUtils.truncate(replyText, 120);
            }
        }

        String status = "sent";
        if (stored.senderId().equals(viewerId)) {
            Instant peerRead = messages.peerReadAt(stored.chatId(), viewerId).orElse(null);
            if (peerRead != null && !peerRead.isBefore(stored.createdAt())) {
                status = "read";
            }
        }

        // algorithm in MessageDto describes content encoding, not the database at-rest cipher.
        // Cloud messages are decrypted by the server and must reach clients as plain text.
        String dtoAlgorithm = ALGORITHM_GOST.equals(stored.algorithm()) ? ALGORITHM_PLAIN : stored.algorithm();

        return new Message(
                stored.id(),
                stored.chatId(),
                stored.senderId(),
                stored.senderUsername(),
                stored.senderNickname(),
                stored.senderAvatarPath(),
                stored.senderAvatarUrl(),
                text,
                dtoAlgorithm,
                stored.kind(),
                stored.createdAt(),
                stored.replyToId(),
                replyText,
                stored.replySenderNickname(),
                status,
                pinScope,
                stored.editedAt(),
                stored.forwardedFromSenderNickname(),
                stored.forwardedFromText()
        );
    }

    /**
     * Расшифровывает at-rest слой сообщения. ГОСТ-записи (включая legacy) открываются
     * MessageCipher'ом; при ошибке формата или аутентификации возвращается DAMAGED_TEXT.
     * Старые записи (plain/ignis-v1) открываются через ChatKey чата.
     */
    private String openText(UUID chatId, String algorithm, String ciphertext, String nonce, String mac) {
        if (ALGORITHM_GOST.equals(algorithm)) {
            try {
                return messageCipher.open(
                        Base64.getDecoder().decode(ciphertext),
                        Base64.getDecoder().decode(nonce),
                        Base64.getDecoder().decode(mac));
            } catch (Exception e) {
                return DAMAGED_TEXT;
            }
        }
        return chatKeys.open(chatId, ciphertext);
    }

    public record DeleteResult(boolean forEveryone, UUID onlyForUser) {
    }

    public record PinResult(UUID messageId, String scope, UUID actorId, boolean pinned) {
    }

    public record ReadResult(UUID lastReadMessageId, Instant readAt) {
    }
}
