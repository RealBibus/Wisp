package com.goping.realtime;

import com.goping.config.LiveLimits;
import com.goping.repository.ChatRepository;
import com.goping.service.ChatService;
import com.goping.web.ClientConfigController;
import com.goping.web.DtoMapper;
import com.goping.web.dto.ApiDtos;
import org.springframework.context.annotation.Lazy;
import org.springframework.stereotype.Component;

import java.time.Instant;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

@Component
public class RealtimeEvents {

    private final RealtimeHub hub;
    private final ChatRepository chats;
    private final ChatService chatService;
    private final DtoMapper mapper;
    private final LiveLimits limits;
    private final com.goping.service.PresenceService presence;

    public RealtimeEvents(RealtimeHub hub,
                          ChatRepository chats,
                          @Lazy ChatService chatService,
                          DtoMapper mapper,
                          LiveLimits limits,
                          com.goping.service.PresenceService presence) {
        this.hub = hub;
        this.chats = chats;
        this.chatService = chatService;
        this.mapper = mapper;
        this.limits = limits;
        this.presence = presence;
    }

    /** Статус пользователя изменился (вручную или истёк таймер) — шлём всем пирам. */
    public void presenceChanged(UUID userId) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "presence");
        event.put("userId", userId.toString());
        event.put("online", presence.isOnline(userId));
        event.put("status", presence.effectiveStatus(userId));
        Instant lastSeen = presence.lastSeenAt(userId);
        if (lastSeen != null) {
            event.put("lastSeenAt", lastSeen.toString());
        }
        Instant until = presence.manualStatusUntil(userId);
        if (until != null) {
            event.put("statusUntil", until.toString());
        }
        for (UUID peer : chatService.listPeerIds(userId)) {
            // Невидимка не видит чужих статусов: ему всё приходит как офлайн,
            // но с честным временем последнего посещения.
            if (presence.hidesPresence(peer)) {
                Map<String, Object> hidden = new LinkedHashMap<>();
                hidden.put("type", "presence");
                hidden.put("userId", userId.toString());
                hidden.put("online", false);
                hidden.put("status", "offline");
                Instant peerLastSeen = presence.lastSeenFor(peer, userId);
                if (peerLastSeen != null) {
                    hidden.put("lastSeenAt", peerLastSeen.toString());
                }
                hub.sendToUser(peer, hidden);
            } else {
                hub.sendToUser(peer, event);
            }
        }
        // И самому источнику — его клиент перечитывает список по этому сигналу.
        hub.sendToUser(userId, event);
    }

    public void messageCreated(UUID chatId, ApiDtos.MessageDto message) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "message.created");
        event.put("chatId", chatId.toString());
        event.put("message", message);
        hub.sendToChat(chatId, event);
        pushChatUpdated(chatId);
    }

    public void messageEdited(UUID chatId, ApiDtos.MessageDto message) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "message.edited");
        event.put("chatId", chatId.toString());
        event.put("message", message);
        hub.sendToChat(chatId, event);
        pushChatUpdated(chatId);
    }

    public void messageDeleted(UUID chatId, UUID messageId, boolean forEveryone, UUID onlyForUser) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "message.deleted");
        event.put("chatId", chatId.toString());
        event.put("messageId", messageId.toString());
        event.put("forEveryone", forEveryone);
        if (forEveryone) {
            hub.sendToChat(chatId, event);
            pushChatUpdated(chatId);
        } else if (onlyForUser != null) {
            hub.sendToUser(onlyForUser, event);
            pushChatUpdatedForUser(chatId, onlyForUser);
        }
    }

    public void messagePinned(UUID chatId, UUID messageId, String scope, UUID actorId, boolean pinned) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "message.pinned");
        event.put("chatId", chatId.toString());
        event.put("messageId", messageId.toString());
        event.put("scope", scope);
        event.put("actorId", actorId.toString());
        event.put("pinned", pinned);

        if ("me".equals(scope)) {
            hub.sendToUser(actorId, event);
        } else {
            hub.sendToChat(chatId, event);
        }
    }

    /** Расшифровка голосового готова/исправлена — оба клиента показывают текст. */
    public void messageTranscript(UUID chatId, UUID messageId, String text) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "message.transcript");
        event.put("chatId", chatId.toString());
        event.put("messageId", messageId.toString());
        event.put("text", text);
        hub.sendToChat(chatId, event);
    }

    public void chatCreated(UUID chatId) {
        pushChatUpdated(chatId);
    }

    /** Чат удалён целиком: предупреждаем участников до того, как данные пропадут. */
    public void chatDeleted(UUID chatId) {
        for (UUID memberId : chats.listMemberIds(chatId)) {
            Map<String, Object> event = new LinkedHashMap<>();
            event.put("type", "chat.deleted");
            event.put("chatId", chatId.toString());
            hub.sendToUser(memberId, event);
        }
    }

    public void typing(UUID chatId, UUID userId) {
        typing(chatId, userId, false);
    }

    /** stopped=true сообщает получателям скрыть индикатор сразу, без таймаута. */
    public void typing(UUID chatId, UUID userId, boolean stopped) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "typing");
        event.put("chatId", chatId.toString());
        event.put("userId", userId.toString());
        if (stopped) {
            event.put("stopped", true);
        }
        hub.sendToChatExcept(chatId, userId, event);
    }

    /** Sent once right after a WebSocket connection is registered. */
    public void limits(UUID userId) {
        hub.sendToUser(userId, limitsEvent());
    }

    /** Broadcast after the admin API changes a runtime limit. */
    public void limitsChanged() {
        hub.sendToAll(limitsEvent());
    }

    private Map<String, Object> limitsEvent() {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "limits");
        event.put("limits", ClientConfigController.dto(limits.get()));
        return event;
    }

    public void pollUpdated(UUID chatId, ApiDtos.PollDto poll) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "poll.updated");
        event.put("chatId", chatId.toString());
        event.put("poll", poll);
        hub.sendToChat(chatId, event);
    }

    public void messagesRead(UUID chatId, UUID readerId, UUID upToMessageId, java.time.Instant readAt) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "messages.read");
        event.put("chatId", chatId.toString());
        event.put("readerId", readerId.toString());
        event.put("readAt", readAt.toString());
        if (upToMessageId != null) {
            event.put("upToMessageId", upToMessageId.toString());
        }
        hub.sendToChat(chatId, event);
    }

    private void pushChatUpdated(UUID chatId) {
        for (UUID memberId : chats.listMemberIds(chatId)) {
            pushChatUpdatedForUser(chatId, memberId);
        }
    }

    private void pushChatUpdatedForUser(UUID chatId, UUID userId) {
        try {
            ApiDtos.ChatDto dto = mapper.chat(chatService.getForUser(chatId, userId));
            Map<String, Object> event = new LinkedHashMap<>();
            event.put("type", "chat.updated");
            event.put("chat", dto);
            hub.sendToUser(userId, event);
        } catch (Exception ignored) {
            // чат мог исчезнуть
        }
    }
}
