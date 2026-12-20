package com.wisp.crypto;

import com.wisp.config.AppProperties;

import org.springframework.stereotype.Component;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Arrays;
import java.util.Base64;
import java.util.HexFormat;

/**
 * Authenticated UTF-8 message encryption using Kuznyechik CTR and HMAC-SHA-256.
 *
 * Ключ задаётся MESSAGE_KEY (64 hex-символа или Base64 от 32 байт); при пустом
 * значении ключ выводится из JWT_SECRET — см. .env.example и application.yml.
 */
@Component
public final class MessageCipher {

    public record Sealed(byte[] ciphertext, byte[] nonce, byte[] mac) {
    }

    private static final SecureRandom RANDOM = new SecureRandom();
    private final byte[] cipherKey;
    private final byte[] macKey;

    public MessageCipher(AppProperties properties) {
        byte[] key;
        String configured = properties.messageKey();
        if (configured == null || configured.isBlank()) {
            // Пусто — ключ выводится из JWT_SECRET (документированное поведение).
            key = derive(properties.jwtSecret().getBytes(StandardCharsets.UTF_8), "wisp-message-master-v1");
        } else {
            key = decodeKey(configured.trim());
        }
        this.cipherKey = derive(key, "wisp-message-ctr-v1");
        this.macKey = derive(key, "wisp-message-mac-v1");
        Arrays.fill(key, (byte) 0);
    }

    /** 64 hex-символа или Base64 от 32 байт. */
    private static byte[] decodeKey(String value) {
        if (value.length() == GostKuznyechik.KEY_SIZE * 2) {
            try {
                return HexFormat.of().parseHex(value);
            } catch (IllegalArgumentException ignored) {
                // не hex — пробуем Base64
            }
        }
        try {
            byte[] decoded = Base64.getDecoder().decode(value);
            if (decoded.length == GostKuznyechik.KEY_SIZE) {
                return decoded;
            }
        } catch (IllegalArgumentException ignored) {
            // не Base64
        }
        throw new IllegalStateException(
                "MESSAGE_KEY must be 64 hexadecimal characters or Base64 of 32 bytes");
    }

    public Sealed seal(String plaintext) {
        byte[] nonce = new byte[GostKuznyechik.NONCE_SIZE];
        RANDOM.nextBytes(nonce);
        byte[] clear = (plaintext == null ? "" : plaintext).getBytes(StandardCharsets.UTF_8);
        byte[] ciphertext = GostKuznyechik.ctr(cipherKey, nonce, clear);
        return new Sealed(ciphertext, nonce, mac(nonce, ciphertext));
    }

    public String open(byte[] ciphertext, byte[] nonce, byte[] mac) throws GeneralSecurityException {
        if (ciphertext == null || nonce == null || mac == null
                || nonce.length != GostKuznyechik.NONCE_SIZE || mac.length != 32) {
            throw new GeneralSecurityException("Invalid sealed message format");
        }
        byte[] expected = mac(nonce, ciphertext);
        if (!MessageDigest.isEqual(expected, mac)) {
            throw new GeneralSecurityException("Message authentication failed");
        }
        byte[] clear = GostKuznyechik.ctr(cipherKey, nonce, ciphertext);
        return new String(clear, StandardCharsets.UTF_8);
    }

    private byte[] mac(byte[] nonce, byte[] ciphertext) {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(macKey, "HmacSHA256"));
            mac.update(nonce);
            return mac.doFinal(ciphertext);
        } catch (GeneralSecurityException e) {
            throw new IllegalStateException("HmacSHA256 is not available", e);
        }
    }

    private static byte[] derive(byte[] key, String label) {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            digest.update(key);
            digest.update(label.getBytes(StandardCharsets.US_ASCII));
            return digest.digest();
        } catch (GeneralSecurityException e) {
            throw new IllegalStateException("SHA-256 is not available", e);
        }
    }
}
