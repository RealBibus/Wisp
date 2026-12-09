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
        String ip
) {
}
