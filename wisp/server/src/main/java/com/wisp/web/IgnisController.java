package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.repository.IgnisIdentityRepository;
import com.wisp.security.RequestContext;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

import java.util.Base64;
import java.util.UUID;

/**
 * Публикация и получение статических ключей Ignis (X25519 + XWing).
 * Приватные ключи никогда не покидают клиента: сервер хранит только публичные бандлы.
 */
@RestController
@RequestMapping("/api/v1/ignis")
public class IgnisController {

    private static final int X25519_PUB_BYTES = 32;
    private static final int XWING_PUB_BYTES = 1216;

    private final IgnisIdentityRepository identities;

    public IgnisController(IgnisIdentityRepository identities) {
        this.identities = identities;
    }

    public record PublishRequest(String x25519, String xwing) {
    }

    public record IdentityResponse(String userId, String x25519, String xwing) {
    }

    @PutMapping("/identity")
    public IdentityResponse publish(@RequestBody PublishRequest body, HttpServletRequest request) {
        UUID userId = RequestContext.userId(request);
        if (body == null || isBlank(body.x25519()) || isBlank(body.xwing())) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR",
                    "x25519 и xwing обязательны");
        }
        byte[] x25519 = decode(body.x25519(), X25519_PUB_BYTES, "x25519");
        byte[] xwing = decode(body.xwing(), XWING_PUB_BYTES, "xwing");
        identities.upsert(userId,
                Base64.getEncoder().encodeToString(x25519),
                Base64.getEncoder().encodeToString(xwing));
        return new IdentityResponse(userId.toString(), body.x25519(), body.xwing());
    }

    @GetMapping("/identity/{userId}")
    public IdentityResponse identity(@PathVariable String userId) {
        UUID id;
        try {
            id = UUID.fromString(userId);
        } catch (IllegalArgumentException e) {
            throw ApiException.notFound();
        }
        return identities.find(id)
                .map(found -> new IdentityResponse(
                        found.userId().toString(), found.x25519Pub(), found.xwingPub()))
                .orElseThrow(ApiException::notFound);
    }

    private static boolean isBlank(String value) {
        return value == null || value.isBlank();
    }

    private static byte[] decode(String value, int expectedLength, String field) {
        try {
            byte[] raw = Base64.getDecoder().decode(value);
            if (raw.length != expectedLength) {
                throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR",
                        field + " должен содержать " + expectedLength + " байт");
            }
            return raw;
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR",
                    field + " должен быть корректным base64");
        }
    }
}
