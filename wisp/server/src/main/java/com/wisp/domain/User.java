package com.wisp.domain;

import java.time.Instant;
import java.time.LocalDate;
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
        Instant updatedAt,
        LocalDate birthDate,
        boolean showBirthDate
) {
    public User(UUID id, String username, String nickname, String bio, String avatarPath,
                String avatarUrl, String bannerPath, String githubId, String telegramId,
                Integer avatarColor, Instant createdAt, Instant updatedAt) {
        this(id, username, nickname, bio, avatarPath, avatarUrl, bannerPath, githubId,
                telegramId, avatarColor, createdAt, updatedAt, null, false);
    }
}
