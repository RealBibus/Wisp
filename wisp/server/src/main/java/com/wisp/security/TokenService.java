package com.wisp.security;

import com.wisp.config.AppProperties;
import com.wisp.error.ApiException;
import io.jsonwebtoken.Claims;
import io.jsonwebtoken.JwtException;
import io.jsonwebtoken.Jwts;
import io.jsonwebtoken.security.Keys;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.stereotype.Service;

import javax.crypto.SecretKey;
import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Instant;
import java.util.Date;
import java.util.UUID;

@Service
public class TokenService {

    private final SecretKey key;
    private final String issuer;
    private final java.time.Duration ttl;
    private final Clock clock;

    public record Issued(String token, Instant expiresAt) {
    }

    public record ParsedToken(UUID userId, UUID sessionId) {
    }

    @Autowired
    public TokenService(AppProperties properties) {
        this(properties, Clock.systemUTC());
    }

    TokenService(AppProperties properties, Clock clock) {
        this.key = Keys.hmacShaKeyFor(properties.jwtSecret().getBytes(StandardCharsets.UTF_8));
        this.issuer = properties.jwtIssuer();
        this.ttl = properties.accessTokenTtl();
        this.clock = clock;
    }

    public Issued issue(UUID userId) {
        return issue(userId, null);
    }

    public Issued issue(UUID userId, UUID sessionId) {
        Instant now = clock.instant();
        Instant expiresAt = now.plus(ttl);

        var builder = Jwts.builder()
                .subject(userId.toString())
                .issuer(issuer)
                .issuedAt(Date.from(now))
                .notBefore(Date.from(now))
                .expiration(Date.from(expiresAt))
                .id(UUID.randomUUID().toString())
                .claim("token_use", "access")
                .signWith(key, Jwts.SIG.HS256);
        if (sessionId != null) {
            builder.claim("sid", sessionId.toString());
        }
        return new Issued(builder.compact(), expiresAt);
    }

    public UUID parse(String rawToken) {
        return parseWithSession(rawToken).userId();
    }

    public ParsedToken parseWithSession(String rawToken) {
        try {
            Claims claims = Jwts.parser()
                    .verifyWith(key)
                    .requireIssuer(issuer)
                    .clockSkewSeconds(30)
                    .build()
                    .parseSignedClaims(rawToken)
                    .getPayload();

            if (!"access".equals(claims.get("token_use", String.class))) {
                throw ApiException.invalidToken();
            }
            UUID userId = UUID.fromString(claims.getSubject());
            String sessionId = claims.get("sid", String.class);
            return new ParsedToken(userId, sessionId == null || sessionId.isBlank()
                    ? null : UUID.fromString(sessionId));
        } catch (JwtException | IllegalArgumentException e) {
            throw ApiException.invalidToken();
        }
    }
}
