package com.wisp.web.dto;

import java.time.Instant;

public record BotDto(
        String id,
        String name,
        String description,
        Instant createdAt,
        String botUserId,
        String username,
        String greeting,
        String capabilities
) {
}
