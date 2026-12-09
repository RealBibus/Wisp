package com.goping.realtime;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.goping.service.ChatService;
import com.goping.service.MessageService;
import com.goping.service.PresenceService;
import com.goping.web.DtoMapper;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.socket.CloseStatus;
import org.springframework.web.socket.TextMessage;
import org.springframework.web.socket.WebSocketSession;
import org.springframework.web.socket.handler.TextWebSocketHandler;

import java.time.Instant;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

@Component
public class RealtimeWebSocketHandler extends TextWebSocketHandler {

    public static final String ATTR_USER_ID = "goping.userId";

    private static final Logger log = LoggerFactory.getLogger(RealtimeWebSocketHandler.class);

    private final RealtimeHub hub;
    private final RealtimeEvents events;
    private final PresenceService presence;
    private final ChatService chats;
    private final CallSignalingService calls;
    private final MessageService messages;
    private final DtoMapper mapper;
    private final ObjectMapper json;

    public RealtimeWebSocketHandler(RealtimeHub hub,
                                    RealtimeEvents events,
                                    PresenceService presence,
                                    ChatService chats,
                                    CallSignalingService calls,
                                    MessageService messages,
                                    DtoMapper mapper,
                                    ObjectMapper json) {
        this.hub = hub;
        this.events = events;
        this.presence = presence;
        this.chats = chats;
        this.calls = calls;
        this.messages = messages;
        this.mapper = mapper;
        this.json = json;
    }

    @Override
    public void afterConnectionEstablished(WebSocketSession session) {
        UUID userId = (UUID) session.getAttributes().get(ATTR_USER_ID);
        if (userId == null) {
            try {
                session.close(CloseStatus.NOT_ACCEPTABLE);
            } catch (Exception ignored) {
            }
            return;
        }
        hub.register(userId, session);
        events.limits(userId);
        presence.heartbeat(userId);
        broadcastPresence(userId, true);
        calls.deliverPendingInvites(userId);
        log.debug("ws connected user={}", userId);
    }

    @Override
    public void afterConnectionClosed(WebSocketSession session, CloseStatus status) {
        UUID userId = (UUID) session.getAttributes().get(ATTR_USER_ID);
        if (userId == null) {
            return;
        }
        hub.unregister(userId, session);
        if (!hub.isConnected(userId)) {
            presence.markOffline(userId);
            broadcastPresence(userId, false);
        }
        log.debug("ws closed user={} status={}", userId, status);
    }

    @Override
    protected void handleTextMessage(WebSocketSession session, TextMessage message) throws Exception {
        UUID userId = (UUID) session.getAttributes().get(ATTR_USER_ID);
        if (userId == null) {
            return;
        }
        JsonNode root = json.readTree(message.getPayload());
        String type = root.path("type").asText("");
        if (type.startsWith("call.")) {
            log.info("ws recv type={} from={}", type, userId);
        }
        switch (type) {
            // Каждый ping — это heartbeat: по нему presence отличает живой
            // сокет от «зомби» после обрыва сети (сессия висит, клиент молчит).
            case "ping" -> { presence.heartbeat(userId); session.sendMessage(new TextMessage("{\"type\":\"pong\"}")); }
            case "typing" -> handleTyping(userId, root);
            case "read" -> handleRead(userId, root);
            case "call.invite" -> { log.info("ws call.invite from={} chatId={}", userId, root.path("chatId").asText()); calls.invite(userId, root); }
            case "call.accept" -> { log.info("ws call.accept from={} callId={}", userId, root.path("callId").asText()); calls.accept(userId, root); }
            case "call.reject" -> { log.info("ws call.reject from={} callId={}", userId, root.path("callId").asText()); calls.reject(userId, root); }
            case "call.end" -> { log.info("ws call.end from={} callId={}", userId, root.path("callId").asText()); calls.end(userId, root); }
            case "call.signal" -> calls.signal(userId, root);
            case "call.rejoin" -> { log.info("ws call.rejoin from={} callId={}", userId, root.path("callId").asText()); calls.rejoin(userId, root); }
            default -> log.debug("unknown ws type={}", type);
        }
    }

    private void handleTyping(UUID userId, JsonNode root) {
        String chatIdRaw = root.path("chatId").asText(null);
        if (chatIdRaw == null || chatIdRaw.isBlank()) {
            return;
        }
        UUID chatId;
        try {
            chatId = UUID.fromString(chatIdRaw);
        } catch (IllegalArgumentException e) {
            return;
        }
        boolean stopped = root.path("stopped").asBoolean(false);
        try {
            if (stopped) {
                presence.clearTyping(chatId, userId);
            } else {
                chats.markTyping(userId, chatId);
            }
        } catch (Exception e) {
            return;
        }
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "typing");
        event.put("chatId", chatId.toString());
        event.put("userId", userId.toString());
        if (stopped) {
            event.put("stopped", true);
        }
        hub.sendToChatExcept(chatId, userId, event);
    }

    private void handleRead(UUID userId, JsonNode root) {
        String chatIdRaw = root.path("chatId").asText(null);
        if (chatIdRaw == null || chatIdRaw.isBlank()) {
            return;
        }
        UUID chatId;
        try {
            chatId = UUID.fromString(chatIdRaw);
        } catch (IllegalArgumentException e) {
            return;
        }
        try {
            MessageService.ReadResult read = messages.markRead(userId, chatId);
            if (read == null) {
                return;
            }
            Map<String, Object> event = new LinkedHashMap<>();
            event.put("type", "messages.read");
            event.put("chatId", chatId.toString());
            event.put("readerId", userId.toString());
            event.put("readAt", read.readAt().toString());
            if (read.lastReadMessageId() != null) {
                event.put("upToMessageId", read.lastReadMessageId().toString());
            }
            hub.sendToChat(chatId, event);
        } catch (Exception e) {
            log.debug("read failed: {}", e.getMessage());
        }
    }

    private void broadcastPresence(UUID userId, boolean connected) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("type", "presence");
        event.put("userId", userId.toString());
        // Невидимка при подключении/отключении выглядит офлайн, как и положено.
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
        for (UUID peer : chats.listPeerIds(userId)) {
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
    }
}
