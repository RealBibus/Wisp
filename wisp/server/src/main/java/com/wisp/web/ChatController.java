package com.wisp.web;

import com.wisp.domain.Message;
import com.wisp.error.ApiException;
import com.wisp.media.MediaStore;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.security.RequestContext;
import com.wisp.service.BotApiService;
import com.wisp.service.ChatService;
import com.wisp.service.MessageService;
import com.wisp.service.builtin.BuiltinBotService;
import com.wisp.web.dto.ApiDtos;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PatchMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RequestPart;
import org.springframework.web.bind.annotation.RestController;
import org.springframework.web.multipart.MultipartFile;

import java.util.List;
import java.util.Map;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/chats")
public class ChatController {

    private final ChatService chats;
    private final MessageService messages;
    private final DtoMapper mapper;
    private final RealtimeEvents realtime;
    private final MediaStore media;
    private final BuiltinBotService builtinBots;
    private final BotApiService botApi;
    private final com.wisp.web.filter.IgnisCloudParts ignisParts;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public ChatController(ChatService chats,
                          MessageService messages,
                          DtoMapper mapper,
                          RealtimeEvents realtime,
                          MediaStore media,
                          BuiltinBotService builtinBots,
                          BotApiService botApi,
                          com.wisp.web.filter.IgnisCloudParts ignisParts,
                          com.wisp.service.ServiceToggleService serviceToggles) {
        this.chats = chats;
        this.messages = messages;
        this.mapper = mapper;
        this.realtime = realtime;
        this.media = media;
        this.builtinBots = builtinBots;
        this.botApi = botApi;
        this.ignisParts = ignisParts;
        this.serviceToggles = serviceToggles;
    }

    @GetMapping
    public ApiDtos.ChatListResponse list(
            @RequestParam(defaultValue = "30") int limit,
            HttpServletRequest request) {
        List<ChatService.EnrichedChat> found = chats.list(RequestContext.userId(request), limit);
        List<ApiDtos.ChatDto> items = found.stream().map(mapper::chat).toList();
        return new ApiDtos.ChatListResponse(items, null);
    }

    @PostMapping
    public ResponseEntity<ApiDtos.ChatDto> create(
            @RequestBody(required = false) ApiDtos.CreateChatRequest body,
            HttpServletRequest request) {
        String username = body == null ? null : body.username();
        boolean secret = body != null && Boolean.TRUE.equals(body.secret());
        ChatService.EnrichedChat chat = chats.createDirect(RequestContext.userId(request), username, secret);
        realtime.chatCreated(chat.chat().id());
        return ResponseEntity.status(HttpStatus.CREATED).body(mapper.chat(chat));
    }

    @PostMapping(value = "/{chatId}/typing")
    public ResponseEntity<Void> typing(@PathVariable String chatId,
                                       @RequestBody(required = false) Map<String, Object> body,
                                       HttpServletRequest request) {
        UUID id = parseChatId(chatId);
        UUID userId = RequestContext.userId(request);
        boolean stopped = body != null && Boolean.TRUE.equals(body.get("stopped"));
        if (stopped) {
            chats.clearTyping(userId, id);
        } else {
            chats.markTyping(userId, id);
        }
        realtime.typing(id, userId, stopped);
        return ResponseEntity.noContent().build();
    }

    @PostMapping("/{chatId}/read")
    public ResponseEntity<Void> read(@PathVariable String chatId, HttpServletRequest request) {
        UUID id = parseChatId(chatId);
        UUID userId = RequestContext.userId(request);
        MessageService.ReadResult result = messages.markRead(userId, id);
        realtime.messagesRead(id, userId, result.lastReadMessageId(), result.readAt());
        return ResponseEntity.noContent().build();
    }


    @PostMapping("/{chatId}/pin")
    public ResponseEntity<Void> pinChat(@PathVariable String chatId, HttpServletRequest request) {
        chats.setPinned(RequestContext.userId(request), parseChatId(chatId), true);
        return ResponseEntity.noContent().build();
    }

    @DeleteMapping("/{chatId}/pin")
    public ResponseEntity<Void> unpinChat(@PathVariable String chatId, HttpServletRequest request) {
        chats.setPinned(RequestContext.userId(request), parseChatId(chatId), false);
        return ResponseEntity.noContent().build();
    }



    @PostMapping("/{chatId}/mute")
    public ResponseEntity<Void> muteChat(@PathVariable String chatId,
                                         @RequestBody(required = false) MuteRequest body,
                                         HttpServletRequest request) {
        chats.setMuted(RequestContext.userId(request), parseChatId(chatId), true,
                body == null ? null : body.minutes());
        return ResponseEntity.noContent().build();
    }

    public record MuteRequest(Integer minutes) {
    }

    @DeleteMapping("/{chatId}/mute")
    public ResponseEntity<Void> unmuteChat(@PathVariable String chatId, HttpServletRequest request) {
        chats.setMuted(RequestContext.userId(request), parseChatId(chatId), false, null);
        return ResponseEntity.noContent().build();
    }


    @DeleteMapping("/{chatId}")
    public ResponseEntity<Void> deleteChat(@PathVariable String chatId, HttpServletRequest request) {
        UUID id = parseChatId(chatId);
        UUID userId = RequestContext.userId(request);
        chats.delete(userId, id);
        return ResponseEntity.noContent().build();
    }

    @GetMapping("/{chatId}/messages")
    public ApiDtos.MessageListResponse messages(
            @PathVariable String chatId,
            @RequestParam(defaultValue = "50") int limit,
            HttpServletRequest request) {
        List<Message> found = messages.list(
                RequestContext.userId(request), parseChatId(chatId), limit);
        List<ApiDtos.MessageDto> items = found.stream().map(mapper::message).toList();
        return new ApiDtos.MessageListResponse(items, null);
    }


    @GetMapping("/{chatId}/pins")
    public ApiDtos.MessageListResponse pins(
            @PathVariable String chatId,
            HttpServletRequest request) {
        List<Message> found = messages.pinned(RequestContext.userId(request), parseChatId(chatId));
        List<ApiDtos.MessageDto> items = found.stream().map(mapper::message).toList();
        return new ApiDtos.MessageListResponse(items, null);
    }

    @PostMapping("/{chatId}/messages")
    public ResponseEntity<ApiDtos.MessageDto> send(
            @PathVariable String chatId,
            @RequestBody(required = false) ApiDtos.SendMessageRequest body,
            HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MESSAGES);
        String text = body == null ? null : body.text();
        String replyToId = body == null ? null : body.replyToId();
        UUID id = parseChatId(chatId);
        Message message = messages.send(
                RequestContext.userId(request), id, text, replyToId,
                body == null ? null : body.algorithm(),
                body == null ? null : body.kind(),
                body == null ? null : body.forwardedFrom(),
                body == null ? null : body.forwardedPreview());
        // Built-in test bot: greet on /start in a direct chat with it.
        builtinBots.onUserText(RequestContext.userId(request), id, text);
        botApi.handleUserText(RequestContext.userId(request), id, text);
        ApiDtos.MessageDto dto = mapper.message(message);
        realtime.messageCreated(id, dto);
        return ResponseEntity.status(HttpStatus.CREATED).body(dto);
    }

    @PostMapping(value = "/{chatId}/messages/voice", consumes = MediaType.MULTIPART_FORM_DATA_VALUE)
    public ResponseEntity<ApiDtos.MessageDto> sendVoice(
            @PathVariable String chatId,
            @RequestPart("audio") MultipartFile audio,
            @RequestParam(value = "durationSec", required = false, defaultValue = "0") int durationSec,
            @RequestParam(value = "replyToId", required = false) String replyToId,
            HttpServletRequest request) throws java.io.IOException {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MEDIA);
        UUID id = parseChatId(chatId);
        String voicePath = media.saveVoice(ignisParts.wrap(request, audio), id);
        try {
            Message message = messages.sendVoice(
                    RequestContext.userId(request), id, voicePath, durationSec, replyToId);
            ApiDtos.MessageDto dto = mapper.message(message);
            realtime.messageCreated(id, dto);
            return ResponseEntity.status(HttpStatus.CREATED).body(dto);
        } catch (RuntimeException e) {
            media.deleteVoice(voicePath);
            throw e;
        }
    }

    @PostMapping(value = "/{chatId}/messages/media", consumes = MediaType.MULTIPART_FORM_DATA_VALUE)
    public ResponseEntity<ApiDtos.MessageDto> sendMedia(
            @PathVariable String chatId,
            @RequestPart("file") MultipartFile file,
            @RequestParam(value = "kind", required = false) String kind,
            HttpServletRequest request) throws java.io.IOException {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MEDIA);
        UUID id = parseChatId(chatId);
        MediaStore.StoredMedia stored = media.saveMedia(ignisParts.wrap(request, file), id);
        try {
            Message message = messages.sendMedia(RequestContext.userId(request), id, kind, stored);
            ApiDtos.MessageDto dto = mapper.message(message);
            realtime.messageCreated(id, dto);
            return ResponseEntity.status(HttpStatus.CREATED).body(dto);
        } catch (RuntimeException e) {
            media.deleteMedia(stored);
            throw e;
        }
    }

    @PatchMapping("/{chatId}/messages/{messageId}")
    public ResponseEntity<ApiDtos.MessageDto> edit(
            @PathVariable String chatId,
            @PathVariable String messageId,
            @RequestBody(required = false) ApiDtos.EditMessageRequest body,
            HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MESSAGES);
        UUID chat = parseChatId(chatId);
        UUID msg = parseId(messageId, "сообщения");
        String text = body == null ? null : body.text();
        Message message = messages.edit(RequestContext.userId(request), chat, msg, text);
        ApiDtos.MessageDto dto = mapper.message(message);
        realtime.messageEdited(chat, dto);
        return ResponseEntity.ok(dto);
    }

    @PostMapping("/{chatId}/messages/forward")
    public ResponseEntity<ApiDtos.MessageDto> forward(
            @PathVariable String chatId,
            @RequestBody(required = false) ApiDtos.ForwardMessageRequest body,
            HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MESSAGES);
        UUID targetChat = parseChatId(chatId);
        if (body == null || body.fromChatId() == null || body.messageId() == null) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR", "fromChatId и messageId обязательны");
        }
        UUID fromChat = parseId(body.fromChatId(), "исходного чата");
        UUID msg = parseId(body.messageId(), "сообщения");
        Message message = messages.forward(RequestContext.userId(request), targetChat, fromChat, msg);
        ApiDtos.MessageDto dto = mapper.message(message);
        realtime.messageCreated(targetChat, dto);
        return ResponseEntity.status(HttpStatus.CREATED).body(dto);
    }

    @DeleteMapping("/{chatId}/messages/{messageId}")
    public ResponseEntity<Void> delete(
            @PathVariable String chatId,
            @PathVariable String messageId,
            @RequestBody(required = false) ApiDtos.DeleteMessageRequest body,
            HttpServletRequest request) {
        boolean forEveryone = body != null && body.forEveryone();
        UUID chat = parseChatId(chatId);
        UUID msg = parseId(messageId, "сообщения");
        MessageService.DeleteResult result = messages.delete(
                RequestContext.userId(request), chat, msg, forEveryone);
        realtime.messageDeleted(chat, msg, result.forEveryone(), result.onlyForUser());
        return ResponseEntity.noContent().build();
    }

    @PostMapping("/{chatId}/messages/{messageId}/pin")
    public ResponseEntity<Void> pin(
            @PathVariable String chatId,
            @PathVariable String messageId,
            @RequestBody(required = false) ApiDtos.PinRequest body,
            HttpServletRequest request) {
        String scope = body == null ? null : body.scope();
        UUID chat = parseChatId(chatId);
        UUID msg = parseId(messageId, "сообщения");
        MessageService.PinResult result = messages.setPin(
                RequestContext.userId(request), chat, msg, scope, true);
        realtime.messagePinned(chat, result.messageId(), result.scope(),
                result.actorId(), result.pinned());
        return ResponseEntity.noContent().build();
    }

    @DeleteMapping("/{chatId}/messages/{messageId}/pin")
    public ResponseEntity<Void> unpin(
            @PathVariable String chatId,
            @PathVariable String messageId,
            @RequestBody(required = false) ApiDtos.PinRequest body,
            HttpServletRequest request) {
        String scope = body == null ? null : body.scope();
        UUID chat = parseChatId(chatId);
        UUID msg = parseId(messageId, "сообщения");
        MessageService.PinResult result = messages.setPin(
                RequestContext.userId(request), chat, msg, scope, false);
        realtime.messagePinned(chat, result.messageId(), result.scope(),
                result.actorId(), result.pinned());
        return ResponseEntity.noContent().build();
    }

    private static UUID parseChatId(String raw) {
        return parseId(raw, "чата");
    }

    private static UUID parseId(String raw, String what) {
        try {
            return UUID.fromString(raw);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID",
                    "Некорректный идентификатор " + what);
        }
    }
}
