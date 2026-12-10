package com.wisp.web;

import com.wisp.crypto.NoiseServerKeys;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RestController;

import java.util.Base64;
import java.util.Map;

/**
 * Публичный бандл ключей сервера для Noise-канала клиент↔сервер
 * (X25519 + XWing/ML-KEM-768). Публичные ключи, секретов здесь нет.
 */
@RestController
public class NoiseController {

    private final NoiseServerKeys keys;

    public NoiseController(NoiseServerKeys keys) {
        this.keys = keys;
    }

    @GetMapping("/api/v1/noise/server")
    public ResponseEntity<Map<String, String>> serverBundle() {
        return ResponseEntity.ok(Map.of(
                "x25519Pub", Base64.getEncoder().encodeToString(keys.x25519Public()),
                "xwingPub", Base64.getEncoder().encodeToString(keys.xwingPublicKey())
        ));
    }
}
