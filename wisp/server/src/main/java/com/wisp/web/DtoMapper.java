package com.wisp.web;

import com.wisp.domain.Chat;
import com.wisp.domain.Message;
import com.wisp.domain.User;
import com.wisp.media.DefaultAvatarService;
import com.wisp.media.MediaStore;
import com.wisp.repository.UserRepository;
import com.wisp.service.AuthService;
import com.wisp.service.BotMessagePayloadCodec;
import com.wisp.service.ChatService;
import com.wisp.service.PresenceService;
import com.wisp.service.builtin.BuiltinBotService;
import com.wisp.web.dto.ApiDtos;
import com.wisp.web.dto.UserDto;
import org.springframework.stereotype.Component;

import java.time.Duration;
import java.time.Instant;
import java.util.List;
import java.util.UUID;




@Component
public class DtoMapper {

    private final MediaStore media;
    private final DefaultAvatarService defaults;
    private final PresenceService presence;
    private final UserRepository users;

    public DtoMapper(MediaStore media, DefaultAvatarService defaults, PresenceService presence,
                     UserRepository users) {
        this.media = media;
        this.defaults = defaults;
        this.presence = presence;
        this.users = users;
    }

    public UserDto user(User user) {
        String avatarUrl = media.url(user.avatarPath(), user.avatarUrl());
        String displayUrl = avatarUrl == null || avatarUrl.isBlank()
                ? defaults.urlFor(user)
                : avatarUrl;
        return new UserDto(
                user.id().toString(),
                user.username(),
                user.nickname(),
                user.bio(),
                avatarUrl,
                user.createdAt(),
                user.updatedAt(),
                presence.isOnline(user.id()),
                presence.lastSeenAt(user.id()),
                presence.effectiveStatus(user.id()),
                presence.manualStatusUntil(user.id()),
                displayUrl,
                media.publicUrl(user.bannerPath()),
                user.birthDate(),
                user.showBirthDate(),
                users.isBot(user.id())
        );
    }


    public UserDto user(User target, UUID viewerId) {
        UserDto full = user(target);
        boolean owner = viewerId != null && viewerId.equals(target.id());
        boolean hideBirthDate = !owner && !target.showBirthDate();
        boolean hidePresence = viewerId != null && !owner && presence.hidesPresence(viewerId);
        if (!hideBirthDate && !hidePresence) {
            return full;
        }

        return new UserDto(
                full.id(),
                full.username(),
                full.nickname(),
                full.bio(),
                full.avatarUrl(),
                full.createdAt(),
                full.updatedAt(),
                hidePresence ? false : full.online(),
                hidePresence ? presence.lastSeenFor(viewerId, target.id()) : full.lastSeenAt(),
                hidePresence ? "offline" : full.status(),
                hidePresence ? null : full.statusUntil(),
                full.avatarDisplayUrl(),
                full.bannerUrl(),
                hideBirthDate ? null : full.birthDate(),
                full.showBirthDate(),
                full.isBot()
        );
    }

    public ApiDtos.AuthResponse auth(AuthService.AuthResult result) {
        long expiresIn = Math.max(0, Duration.between(java.time.Instant.now(), result.expiresAt()).toSeconds());
        return new ApiDtos.AuthResponse(
                user(result.user()),
                "Bearer",
                result.accessToken(),
                result.refreshToken(),
                expiresIn,
                result.expiresAt()
        );
    }

    public ApiDtos.ChatDto chat(ChatService.EnrichedChat enriched) {
        Chat chat = enriched.chat();
        User peer = chat.peerUserId() == null
                ? null
                : users.findById(chat.peerUserId()).orElse(null);
        String avatarUrl = media.url(chat.avatarPath(), chat.avatarUrl());
        String displayUrl = avatarUrl;
        if ("favorites".equals(chat.kind())) {
            displayUrl = defaults.favoritesUrl();
        } else if (displayUrl == null || displayUrl.isBlank()) {
            displayUrl = peer == null
                    ? defaults.urlFor(chat.title(), chat.username())
                    : defaults.urlFor(peer);
        }

        boolean mutedNow = chat.mutedAt() != null
                && (chat.mutedUntil() == null || chat.mutedUntil().isAfter(Instant.now()));
        return new ApiDtos.ChatDto(
                chat.id().toString(),
                chat.kind(),
                chat.title(),
                chat.username(),
                avatarUrl,
                chat.createdAt(),
                chat.peerUserId() == null ? null : chat.peerUserId().toString(),
                enriched.lastMessageText(),
                enriched.lastMessageAt(),
                enriched.peerOnline(),
                enriched.peerLastSeenAt(),
                enriched.peerStatus(),
                enriched.peerTyping(),
                enriched.unreadCount(),
                displayUrl,
                chat.pinnedAt() != null,
                mutedNow,
                mutedNow ? chat.mutedUntil() : null,
                peer == null ? null : peer.bio(),
                peer != null && users.isBot(peer.id()),
                peer != null && BuiltinBotService.isSystemBotUsername(peer.username())
        );
    }

    public ApiDtos.MessageDto message(Message message) {
        ApiDtos.ReplyPreviewDto reply = null;
        if (message.replyToId() != null) {
            reply = new ApiDtos.ReplyPreviewDto(
                    message.replyToId().toString(),
                    message.replyToText() == null ? "" : message.replyToText(),
                    message.replyToSenderNickname() == null ? "" : message.replyToSenderNickname()
            );
        }
        String text = message.text();
        List<ApiDtos.BotButtonDto> buttons = List.of();
        String callbackData = null;
        if ("bot".equals(message.kind())) {
            ApiDtos.BotMessagePayload payload = BotMessagePayloadCodec.decode(text);
            text = payload.text();
            buttons = payload.buttons();
        } else if ("bot_callback".equals(message.kind())) {
            ApiDtos.BotCallbackPayload callback = BotMessagePayloadCodec.decodeCallback(text);
            callbackData = callback.callbackData();
            // Render the pressed button's label; never raw callback data or raw JSON.
            text = BotMessagePayloadCodec.callbackLabel(callback);
        }
        if ("voice".equals(message.kind())) {
            text = rewriteVoiceText(text);
        }
        String senderAvatar = media.url(message.senderAvatarPath(), message.senderAvatarUrl());
        String senderDisplayAvatar = senderAvatar;
        if (senderDisplayAvatar == null || senderDisplayAvatar.isBlank()) {
            senderDisplayAvatar = message.senderId() == null
                    ? defaults.urlFor(message.senderNickname(), message.senderUsername())
                    : users.findById(message.senderId())
                            .map(defaults::urlFor)
                            .orElseGet(() -> defaults.urlFor(message.senderNickname(), message.senderUsername()));
        }
        return new ApiDtos.MessageDto(
                message.id().toString(),
                message.chatId().toString(),
                new ApiDtos.MessageSenderDto(
                        message.senderId().toString(),
                        message.senderUsername(),
                        message.senderNickname(),
                        senderAvatar,
                        senderDisplayAvatar
                ),
                text,
                message.algorithm(),
                message.kind(),
                message.createdAt(),
                reply,
                message.deliveryStatus(),
                message.pinScope(),
                message.editedAt(),
                message.forwardedFromSenderNickname(),
                message.forwardedFromText(),
                buttons,
                callbackData
        );
    }

    private String rewriteVoiceText(String text) {
        if (text == null) return null;


        java.util.regex.Matcher m = java.util.regex.Pattern
                .compile("\"(path|url)\"\\s*:\\s*\"([^\"]+)\"")
                .matcher(text);
        StringBuilder result = new StringBuilder();
        int cursor = 0;
        while (m.find()) {
            String path = m.group(2);
            String url = path.startsWith("http://") || path.startsWith("https://")
                    ? path : media.publicUrl(path);
            if (url == null || url.equals(path)) {
                continue;
            }
            result.append(text, cursor, m.start(2)).append(url);
            cursor = m.end(2);
        }
        if (cursor == 0) return text;
        return result.append(text, cursor, text.length()).toString();
    }
}
