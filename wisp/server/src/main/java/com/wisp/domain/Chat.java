package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;










public record Chat(
        UUID id,
        String kind,
        String title,
        String username,
        String avatarPath,
        String avatarUrl,
        Instant createdAt,
        UUID peerUserId,
        Instant pinnedAt,
        Instant mutedAt,
        Instant mutedUntil
) {


    public Chat(UUID id, String kind, String title, String username,
                String avatarPath, String avatarUrl, Instant createdAt, UUID peerUserId) {
        this(id, kind, title, username, avatarPath, avatarUrl, createdAt, peerUserId, null, null, null);
    }
}
