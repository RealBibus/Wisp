package com.goping.web;

import com.goping.security.RequestContext;
import com.goping.service.PresenceService;
import com.goping.realtime.RealtimeEvents;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/presence")
public class PresenceController {

    private static final Set<String> STATUSES = Set.of("online", "idle", "dnd", "invisible");

    private final PresenceService presence;
    private final RealtimeEvents events;

    public PresenceController(PresenceService presence, RealtimeEvents events) {
        this.presence = presence;
        this.events = events;
    }

    @PostMapping("/heartbeat")
    public ResponseEntity<Void> heartbeat(HttpServletRequest request) {
        presence.heartbeat(RequestContext.userId(request));
        return ResponseEntity.noContent().build();
    }

    /**
     * Ручной статус как в Discord. durationMinutes == null — до смены вручную,
     * иначе сервер сам вернёт обычный статус через указанное время.
     */
    @PostMapping("/status")
    public ResponseEntity<Void> setStatus(@RequestBody StatusRequest body, HttpServletRequest request) {
        String status = body == null || body.status() == null
                ? "online"
                : body.status().trim().toLowerCase(Locale.ROOT);
        if (!STATUSES.contains(status)) {
            status = "online";
        }
        Instant until = null;
        if (body != null && body.durationMinutes() != null && body.durationMinutes() > 0) {
            until = Instant.now().plus(body.durationMinutes(), ChronoUnit.MINUTES);
        }
        UUID userId = RequestContext.userId(request);
        presence.setManualStatus(userId, status, until);
        events.presenceChanged(userId);
        return ResponseEntity.noContent().build();
    }

    public record StatusRequest(String status, Integer durationMinutes) {
    }
}
