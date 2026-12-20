package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;

public record UserBot(
        UUID id,
        UUID userId,
        UUID botUserId,
        String name,
        String description,
        String apiKeyHash,
        Instant createdAt,
        String greeting,
        String capabilities
) {
    public UserBot(UUID id, UUID userId, UUID botUserId, String name, String description,
                   String apiKeyHash, Instant createdAt) {
        this(id, userId, botUserId, name, description, apiKeyHash, createdAt, "", "echo");
    }
}
