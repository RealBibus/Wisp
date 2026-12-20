package com.wisp.service;

import com.wisp.domain.Chat;
import com.wisp.domain.Message;
import com.wisp.domain.User;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.repository.ChatRepository;
import com.wisp.repository.UserRepository;
import com.wisp.service.builtin.BuiltinBotService;
import com.wisp.util.TextUtils;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;




@Service
public class ChatService {

    private static final int PREVIEW_MAX = 80;
    private static final String FAVORITES_KIND = "favorites";
    private static final String FAVORITES_TITLE = "Favorites";
    public static final String KIND_DIRECT = "direct";
    public static final String KIND_SECRET = "secret";

    private final ChatRepository chats;
    private final UserRepository users;
    private final MessageService messages;
    private final PresenceService presence;
    private final BuiltinBotService builtinBots;
    private final RealtimeEvents realtime;

    public ChatService(ChatRepository chats,
                       UserRepository users,
                       MessageService messages,
                       PresenceService presence,
                       BuiltinBotService builtinBots,
                       @org.springframework.context.annotation.Lazy RealtimeEvents realtime) {
        this.chats = chats;
        this.users = users;
        this.messages = messages;
        this.presence = presence;
        this.builtinBots = builtinBots;
        this.realtime = realtime;
    }

    @Transactional
    public List<EnrichedChat> list(UUID userId, int limit) {
        int safeLimit = Math.max(1, Math.min(limit, 100));
        presence.heartbeat(userId);
        ensureFavorites(userId);
        List<Chat> found = chats.listForUser(userId, safeLimit);
        List<EnrichedChat> result = new ArrayList<>(found.size());
        for (Chat chat : found) {
            result.add(enrich(chat, userId));
        }
        return result;
    }

    public EnrichedChat getForUser(UUID chatId, UUID userId) {
        Chat chat = chats.findForUser(chatId, userId).orElseThrow(ApiException::notFound);
        return enrich(chat, userId);
    }





    @Transactional
    public EnrichedChat createDirect(UUID userId, String rawUsername) {
        return createDirect(userId, rawUsername, false);
    }

    @Transactional
    public EnrichedChat createDirect(UUID userId, String rawUsername, boolean secret) {
        String username = Validation.normalizeUsername(rawUsername);
        if (username.isEmpty()) {
            throw new ValidationException(Map.of("username", "укажите имя пользователя"));
        }

        User peer = users.findByUsername(username).orElseThrow(() -> new ApiException(
                HttpStatus.NOT_FOUND, "NOT_FOUND", "Пользователь не найден"));
        if (peer.id().equals(userId)) {
            throw new ValidationException(Map.of("username", "нельзя создать чат с самим собой"));
        }

        String kind = secret ? KIND_SECRET : KIND_DIRECT;
        Chat existing = chats.findDirectBetween(userId, peer.id(), kind).orElse(null);
        if (existing != null) {
            builtinBots.maybeGreetOnLaunch(userId, existing);
            return enrich(existing, userId);
        }

        UUID chatId = UUID.randomUUID();
        chats.createDirect(chatId, kind, userId, peer.id(), Instant.now());
        Chat created = chats.findForUser(chatId, userId).orElseThrow(ApiException::notFound);
        builtinBots.maybeGreetOnLaunch(userId, created);
        return enrich(created, userId);
    }


    @Transactional
    public EnrichedChat ensureFavorites(UUID userId) {
        Chat existing = chats.findByKindForUser(userId, FAVORITES_KIND).orElse(null);
        if (existing != null) {
            return enrich(existing, userId);
        }

        UUID chatId = UUID.randomUUID();
        chats.createFavorites(chatId, userId, FAVORITES_TITLE, Instant.now());
        Chat created = chats.findForUser(chatId, userId).orElseThrow(ApiException::notFound);
        return enrich(created, userId);
    }

    public void markTyping(UUID userId, UUID chatId) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
        presence.setTyping(chatId, userId);
    }

    public void clearTyping(UUID userId, UUID chatId) {
        if (!chats.isMember(chatId, userId)) {
            return;
        }
        presence.clearTyping(chatId, userId);
    }

    public List<UUID> listPeerIds(UUID userId) {
        return chats.listPeerUserIds(userId);
    }


    public void setPinned(UUID userId, UUID chatId, boolean pinned) {
        requireMember(userId, chatId);
        chats.setPinned(chatId, userId, pinned ? Instant.now() : null);
    }


    public void setMuted(UUID userId, UUID chatId, boolean muted, Integer minutes) {
        requireMember(userId, chatId);
        Instant until = muted && minutes != null ? Instant.now().plusSeconds(minutes * 60L) : null;
        chats.setMuted(chatId, userId, muted, until);
    }


    public void delete(UUID userId, UUID chatId) {
        requireMember(userId, chatId);
        realtime.chatDeleted(chatId);
        chats.deleteCompletely(chatId);
    }

    private void requireMember(UUID userId, UUID chatId) {
        if (!chats.isMember(chatId, userId)) {
            throw ApiException.notFound();
        }
    }

    private EnrichedChat enrich(Chat chat, UUID viewerId) {
        Message latest = messages.latestForChat(chat.id(), viewerId);
        String preview = latest == null ? null : previewText(latest);
        Instant lastAt = latest == null ? null : latest.createdAt();

        UUID peerId = chat.peerUserId();


        boolean viewerInvisible = presence.hidesPresence(viewerId);
        boolean online = !viewerInvisible && peerId != null && presence.isOnline(peerId);
        Instant lastSeen = peerId == null ? null : presence.lastSeenFor(viewerId, peerId);
        String peerStatus = viewerInvisible || peerId == null ? null : presence.effectiveStatus(peerId);
        boolean typing = presence.peerTyping(chat.id(), viewerId);

        int unread = messages.unreadCount(chat.id(), viewerId);
        return new EnrichedChat(chat, preview, lastAt, online, lastSeen, peerStatus, typing, unread);
    }

    private static String previewText(Message message) {
        if (message == null) return null;
        if ("call".equals(message.kind())) {
            return callPreview(message.text());
        }
        if ("voice".equals(message.kind())) {
            return "Voice message";
        }


        if ("photo".equals(message.kind())) {
            return "Photo";
        }
        if ("video".equals(message.kind())) {
            return "Video";
        }
        if ("file".equals(message.kind())) {
            return "File";
        }
        if ("bot".equals(message.kind())) {
            // Bot payloads are JSON: preview the decoded text, never the raw payload.
            return BotMessagePayloadCodec.tryDecode(message.text())
                    .map(p -> previewText(BotMessagePayloadCodec.botText(p)))
                    .orElse(BotMessagePayloadCodec.GENERIC_BOT_TEXT);
        }
        if ("bot_callback".equals(message.kind())) {
            return previewText(BotMessagePayloadCodec.callbackLabel(
                    BotMessagePayloadCodec.decodeCallback(message.text())));
        }
        return previewText(message.text());
    }

    private static String callPreview(String payload) {
        String status = "ended";
        long sec = 0;
        if (payload != null) {
            if (payload.contains("\"status\":\"missed\"")) status = "missed";
            else if (payload.contains("\"status\":\"declined\"")) status = "declined";
            else if (payload.contains("\"status\":\"cancelled\"")) status = "missed";
            else if (payload.contains("\"status\":\"ended\"")) status = "ended";
            java.util.regex.Matcher m = java.util.regex.Pattern.compile("\"durationSec\"\\s*:\\s*(\\d+)").matcher(payload);
            if (m.find()) {
                try { sec = Long.parseLong(m.group(1)); } catch (NumberFormatException ignored) { }
            }
        }
        return switch (status) {
            case "missed" -> "Missed call";
            case "declined" -> "Call declined";
            default -> sec > 0 ? "Call ended · " + formatDuration(sec) : "Call ended";
        };
    }

    private static String formatDuration(long sec) {
        long h = sec / 3600;
        long m = (sec % 3600) / 60;
        long s = sec % 60;
        if (h > 0) return String.format("%d:%02d:%02d", h, m, s);
        return String.format("%d:%02d", m, s);
    }

    private static String previewText(String text) {
        if (text == null) {
            return null;
        }
        String flat = text.replace('\n', ' ').replace('\r', ' ').trim();
        return TextUtils.truncate(flat, PREVIEW_MAX);
    }

    public record EnrichedChat(
            Chat chat,
            String lastMessageText,
            Instant lastMessageAt,
            boolean peerOnline,
            Instant peerLastSeenAt,
            String peerStatus,
            boolean peerTyping,
            int unreadCount
    ) {
    }
}
