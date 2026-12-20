package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;




public record Session(
        UUID id,
        UUID userId,
        String tokenHash,
        Instant expiresAt,
        Instant createdAt,
        Instant revokedAt,
        String userAgent,
        String ip,
        String device,
        String platform,
        String city,
        Instant lastSeenAt
) {
    public Session(UUID id, UUID userId, String tokenHash, Instant expiresAt,
                   Instant createdAt, Instant revokedAt, String userAgent, String ip) {
        this(id, userId, tokenHash, expiresAt, createdAt, revokedAt, userAgent, ip,
                "", "", null, createdAt);
    }
}
