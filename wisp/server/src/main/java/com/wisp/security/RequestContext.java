package com.wisp.security;

import com.wisp.error.ApiException;
import jakarta.servlet.http.HttpServletRequest;

import java.util.UUID;




public final class RequestContext {

    public static final String REQUEST_ID_ATTRIBUTE = "requestId";
    public static final String USER_ID_ATTRIBUTE = "userId";
    public static final String SESSION_ID_ATTRIBUTE = "sessionId";

    private RequestContext() {
    }

    public static String requestId(HttpServletRequest request) {
        Object value = request.getAttribute(REQUEST_ID_ATTRIBUTE);
        return value instanceof String id ? id : null;
    }

    public static UUID userId(HttpServletRequest request) {
        Object value = request.getAttribute(USER_ID_ATTRIBUTE);
        if (value instanceof UUID id) {
            return id;
        }
        throw ApiException.unauthorized();
    }

    public static UUID sessionId(HttpServletRequest request) {
        Object value = request.getAttribute(SESSION_ID_ATTRIBUTE);
        return value instanceof UUID id ? id : null;
    }

    public static String clientIp(HttpServletRequest request) {
        String remote = request.getRemoteAddr();
        if (remote == null || remote.isBlank()) return "";
        if (remote.equals("0:0:0:0:0:0:0:1") || remote.equals("::1")) return "127.0.0.1";
        return remote;
    }
}
