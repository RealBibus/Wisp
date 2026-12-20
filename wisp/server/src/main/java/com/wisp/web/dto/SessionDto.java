package com.wisp.web.dto;

import java.time.Instant;

public record SessionDto(
        String id,
        String device,
        String platform,
        String ip,
        String city,
        String userAgent,
        Instant createdAt,
        Instant lastSeenAt,
        boolean current
) {
}
