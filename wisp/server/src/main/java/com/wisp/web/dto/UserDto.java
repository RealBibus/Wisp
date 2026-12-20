package com.wisp.web.dto;

import com.fasterxml.jackson.annotation.JsonInclude;

import java.time.Instant;
import java.time.LocalDate;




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
        String bannerUrl,
        @JsonInclude(JsonInclude.Include.NON_NULL) LocalDate birthDate,
        boolean showBirthDate,
        boolean isBot
) {
    public UserDto(String id, String username, String nickname, String bio, String avatarUrl,
                   Instant createdAt, Instant updatedAt, boolean online, Instant lastSeenAt,
                   String status, Instant statusUntil, String avatarDisplayUrl, String bannerUrl) {
        this(id, username, nickname, bio, avatarUrl, createdAt, updatedAt, online, lastSeenAt,
                status, statusUntil, avatarDisplayUrl, bannerUrl, null, false, false);
    }
}
