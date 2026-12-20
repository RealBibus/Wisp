package com.wisp.service;

import com.wisp.domain.Session;
import com.wisp.error.ApiException;
import com.wisp.repository.SessionRepository;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;

import java.time.Instant;
import java.util.List;
import java.util.UUID;

@Service
public class SessionService {

    private final SessionRepository sessions;

    public SessionService(SessionRepository sessions) {
        this.sessions = sessions;
    }

    public List<Session> activeFor(UUID userId) {
        return sessions.findActiveByUserId(userId, Instant.now());
    }

    public void revokeOwned(UUID userId, UUID sessionId) {
        revokeOwned(userId, sessionId, null);
    }

    public void revokeOwned(UUID userId, UUID sessionId, UUID currentSessionId) {
        if (currentSessionId != null && currentSessionId.equals(sessionId)) {
            throw new ApiException(HttpStatus.CONFLICT, "CANNOT_REVOKE_CURRENT",
                    "Cannot revoke the current session");
        }
        if (!sessions.revokeOwnedActive(sessionId, userId, Instant.now())) {
            throw ApiException.notFound();
        }
    }

    public void revokeOthers(UUID userId, UUID currentSessionId) {
        sessions.revokeOtherActiveForUser(userId, currentSessionId, Instant.now());
    }
}
