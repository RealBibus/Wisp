package com.wisp.web.dto;

import java.time.Instant;




public record UserDto(
        String id,
        String username,
        String nickname,
        String bio,
        String avatarUrl,
        Instant createdAt,
        Instant updatedAt,
        boolean online,
        Instant lastSeenAt,
        String status,
        Instant statusUntil,
        String avatarDisplayUrl,
        String bannerUrl
) {
}
