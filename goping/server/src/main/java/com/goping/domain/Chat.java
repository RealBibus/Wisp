package com.goping.domain;

import java.time.Instant;
import java.util.UUID;

/**
 * Минимальное представление чата.
 * Для личных чатов заголовок и аватар собеседника вычисляются из
 * chat_members, поэтому остаются актуальными после смены профиля.
 *
 * <p>pinnedAt/mutedAt/mutedUntil — флаги membership текущего пользователя:
 * закрепление чата вверху списка и заглушение уведомлений (mutedUntil
 * равен null, пока мьют активен без срока).</p>
 */
public record Chat(
        UUID id,
        String kind,
        String title,
        String username,
        String avatarPath,
        String avatarUrl,
        Instant createdAt,
        UUID peerUserId,
        Instant pinnedAt,
        Instant mutedAt,
        Instant mutedUntil
) {

    /** Convenience для мест, где флаги membership не важны. */
    public Chat(UUID id, String kind, String title, String username,
                String avatarPath, String avatarUrl, Instant createdAt, UUID peerUserId) {
        this(id, kind, title, username, avatarPath, avatarUrl, createdAt, peerUserId, null, null, null);
    }
}
