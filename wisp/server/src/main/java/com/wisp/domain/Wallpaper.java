package com.wisp.domain;

import java.time.Instant;
import java.util.UUID;

public record Wallpaper(
        UUID id,
        UUID ownerId,
        String title,
        String settingsJson,
        String thumbnailData,
        Instant createdAt,
        int downloads
) {
}
