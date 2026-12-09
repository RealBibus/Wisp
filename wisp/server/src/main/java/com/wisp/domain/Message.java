package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;





public record Message(
        UUID id,
        UUID chatId,
        UUID senderId,
        String senderUsername,
        String senderNickname,
        String senderAvatarPath,
        String senderAvatarUrl,
        String text,
        String algorithm,
        String kind,
        Instant createdAt,
        UUID replyToId,
        String replyToText,
        String replyToSenderNickname,
        String deliveryStatus,
        String pinScope,
        Instant editedAt,
        String forwardedFromSenderNickname,
        String forwardedFromText
) {
}
