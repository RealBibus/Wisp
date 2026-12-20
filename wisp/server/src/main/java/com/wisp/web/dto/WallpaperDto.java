package com.wisp.web.dto;

import java.time.Instant;
import java.util.List;

public record WallpaperDto(
        String id,
        String title,
        String author,
        String authorUsername,
        String thumbnailData,
        String settingsJson,
        Instant createdAt,
        int downloads
) {
    public record ListResponse(List<WallpaperDto> items) {
    }

    public record CreateRequest(String title, String settingsJson, String thumbnailData) {
    }

    public record DownloadResponse(String fileName, String thumbnailData) {
    }
}
