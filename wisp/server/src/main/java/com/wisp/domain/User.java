package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;








public record User(
        UUID id,
        String username,
        String nickname,
        String bio,
        String avatarPath,
        String avatarUrl,
        String bannerPath,
        String githubId,
        String telegramId,
        Integer avatarColor,
        Instant createdAt,
        Instant updatedAt
) {
}
