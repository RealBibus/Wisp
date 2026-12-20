package com.wisp.web;

import com.wisp.domain.Session;
import com.wisp.error.ApiException;
import com.wisp.security.RequestContext;
import com.wisp.service.SessionService;
import com.wisp.web.dto.ApiDtos;
import com.wisp.web.dto.SessionDto;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;

import java.util.List;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/sessions")
public class SessionController {

    private final SessionService sessions;

    public SessionController(SessionService sessions) {
        this.sessions = sessions;
    }

    @GetMapping
    public ApiDtos.SessionListResponse list(HttpServletRequest request) {
        UUID userId = RequestContext.userId(request);
        UUID currentSessionId = RequestContext.sessionId(request);
        List<SessionDto> items = sessions.activeFor(userId).stream()
                .map(session -> toDto(session, currentSessionId))
                .toList();
        return new ApiDtos.SessionListResponse(items);
    }

    @DeleteMapping("/others")
    @ResponseStatus(HttpStatus.NO_CONTENT)
    public void deleteOthers(HttpServletRequest request) {
        sessions.revokeOthers(RequestContext.userId(request), RequestContext.sessionId(request));
    }

    @DeleteMapping("/{id}")
    @ResponseStatus(HttpStatus.NO_CONTENT)
    public void delete(@PathVariable String id, HttpServletRequest request) {
        UUID sessionId;
        try {
            sessionId = UUID.fromString(id);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор сессии");
        }
        sessions.revokeOwned(RequestContext.userId(request), sessionId, RequestContext.sessionId(request));
    }

    private static SessionDto toDto(Session session, UUID currentSessionId) {
        return new SessionDto(
                session.id().toString(),
                session.device(),
                session.platform(),
                session.ip(),
                session.city(),
                session.userAgent(),
                session.createdAt(),
                session.lastSeenAt(),
                currentSessionId != null && currentSessionId.equals(session.id())
        );
    }
}
