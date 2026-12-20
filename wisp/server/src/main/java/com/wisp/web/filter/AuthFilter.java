package com.wisp.web.filter;

import com.wisp.error.ApiException;
import com.wisp.security.RequestContext;
import com.wisp.security.TokenService;
import com.wisp.web.ErrorResponseWriter;
import com.fasterxml.jackson.databind.ObjectMapper;
import jakarta.servlet.FilterChain;
import jakarta.servlet.ServletException;
import jakarta.servlet.http.HttpServletRequest;
import jakarta.servlet.http.HttpServletResponse;
import org.springframework.core.Ordered;
import org.springframework.core.annotation.Order;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Component;
import org.springframework.web.filter.OncePerRequestFilter;

import java.io.IOException;
import java.util.Set;
import java.util.UUID;




@Component
@Order(Ordered.HIGHEST_PRECEDENCE + 3)
public class AuthFilter extends OncePerRequestFilter {

    private static final Set<String> PUBLIC_PATHS = Set.of(
            "/api/v1/auth/token",
            "/api/v1/auth/refresh",
            "/api/v1/auth/logout",
            "/api/v1/auth/github/start",
            "/api/v1/auth/github/callback",
            "/api/v1/auth/github/poll",
            "/api/v1/auth/telegram",
            "/api/v1/auth/telegram/start",
            "/api/v1/auth/telegram/poll",
            "/api/v1/users/username-available",
            "/api/v1/noise/server"
    );

    private final TokenService tokens;
    private final ObjectMapper objectMapper;

    public AuthFilter(TokenService tokens, ObjectMapper objectMapper) {
        this.tokens = tokens;
        this.objectMapper = objectMapper;
    }

    @Override
    protected void doFilterInternal(HttpServletRequest request,
                                    HttpServletResponse response,
                                    FilterChain filterChain) throws ServletException, IOException {
        if ("OPTIONS".equalsIgnoreCase(request.getMethod())) {
            filterChain.doFilter(request, response);
            return;
        }

        String path = request.getRequestURI();
        if (!path.startsWith("/api/v1/")
                || PUBLIC_PATHS.contains(path)
                || path.startsWith("/api/v1/admin/")
                || path.startsWith("/api/v1/bot-api/")
                || path.startsWith("/api/v1/ws")) {
            filterChain.doFilter(request, response);
            return;
        }

        String header = request.getHeader("Authorization");
        if (header == null || !header.regionMatches(true, 0, "Bearer ", 0, 7)) {
            unauthorized(request, response);
            return;
        }

        String rawToken = header.substring(7).trim();
        if (rawToken.isEmpty()) {
            unauthorized(request, response);
            return;
        }

        try {
            TokenService.ParsedToken parsed = tokens.parseWithSession(rawToken);
            request.setAttribute(RequestContext.USER_ID_ATTRIBUTE, parsed.userId());
            if (parsed.sessionId() != null) {
                request.setAttribute(RequestContext.SESSION_ID_ATTRIBUTE, parsed.sessionId());
            }
        } catch (ApiException e) {
            ErrorResponseWriter.write(response, objectMapper, HttpStatus.UNAUTHORIZED,
                    e.code(), e.getMessage(), e.details(), RequestContext.requestId(request));
            return;
        }

        filterChain.doFilter(request, response);
    }

    private void unauthorized(HttpServletRequest request, HttpServletResponse response) throws IOException {
        ErrorResponseWriter.write(response, objectMapper, HttpStatus.UNAUTHORIZED,
                "UNAUTHORIZED", "Требуется авторизация", null, RequestContext.requestId(request));
    }
}
