package com.wisp.crypto;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Arrays;
import java.util.Base64;

/**
 * Noise-канал клиент↔сервер (протокол Ignis-v1, роль респондера = сервер):
 * XX-хендшейк (e, ee, s, es + se) с XWing-гибридом, транспорт XChaCha20-Poly1305.
 * Формат фреймов байт-в-байт совпадает с IgnisHandshake в Wisp.Ignis (C#) и web.
 */
public class NoiseTransport {

    private static final byte[] PROTOCOL_NAME = "Ignis-v1".getBytes(StandardCharsets.US_ASCII);
    private static final int TAG_SIZE = 16;
    private static final int XWING_CT_SIZE = XWingJava.CIPHERTEXT_SIZE;
    private static final SecureRandom RANDOM = new SecureRandom();

    private final byte[] staticPrivate;
    private final byte[] staticPublic;
    private final byte[] xwingDecapsulationKey;

    private byte[] h;
    private byte[] ck;
    private byte[] cipherKey;
    private long cipherNonce;
    private byte[] ephemeralPrivate;
    private byte[] remoteEphemeral;
    private byte[] remoteStatic;

    private byte[] sendingKey;
    private byte[] receivingKey;

    public NoiseTransport(byte[] x25519Private, byte[] x25519Public, byte[] xwingDecapsulationKey) {
        this.staticPrivate = x25519Private.clone();
        this.staticPublic = x25519Public.clone();
        this.xwingDecapsulationKey = xwingDecapsulationKey.clone();
        this.h = new byte[32];
        System.arraycopy(PROTOCOL_NAME, 0, this.h, 0, Math.min(PROTOCOL_NAME.length, 32));
        this.ck = this.h.clone();
    }

    public static boolean isProtocolName(byte[] name) {
        return Arrays.equals(name, PROTOCOL_NAME);
    }

    // ---- хендшейк (сервер = респондер) ----

    /** Читает message1 (-> e); возвращает payload (у нас пустой). */
    public byte[] readMessage1(byte[] message) {
        if (message == null || message.length < 32) {
            throw new IllegalArgumentException("noise message 1 too short");
        }
        remoteEphemeral = Arrays.copyOfRange(message, 0, 32);
        mixHash(remoteEphemeral);
        byte[] body = Arrays.copyOfRange(message, 32, message.length);
        byte[] payload = decrypt(body);
        mixHash(body);
        return payload;
    }

    /** Пишет message2 (<- e, ee, s, es). */
    public byte[] writeMessage2() {
        ephemeralPrivate = XWingJava.x25519GeneratePrivate();
        byte[] ePublic = XWingJava.x25519PublicFromPrivate(ephemeralPrivate);
        mixHash(ePublic);
        mixKey(XWingJava.x25519SharedSecret(ephemeralPrivate, remoteEphemeral));      // ee
        byte[] sPart = encrypt(staticPublic);                                          // s
        mixHash(sPart);
        mixKey(XWingJava.x25519SharedSecret(staticPrivate, remoteEphemeral));         // es
        byte[] body = encrypt(new byte[0]);
        mixHash(body);

        byte[] out = new byte[32 + sPart.length + body.length];
        System.arraycopy(ePublic, 0, out, 0, 32);
        System.arraycopy(sPart, 0, out, 32, sPart.length);
        System.arraycopy(body, 0, out, 32 + sPart.length, body.length);
        return out;
    }

    /** Читает message3 (-> s, se, pq) и подготавливает транспортные ключи. */
    public void readMessage3(byte[] message) {
        int sPartLen = 32 + TAG_SIZE;
        if (message == null || message.length < sPartLen + XWING_CT_SIZE + TAG_SIZE) {
            throw new IllegalArgumentException("noise message 3 too short");
        }
        byte[] sPart = Arrays.copyOfRange(message, 0, sPartLen);
        remoteStatic = decrypt(sPart);                                                 // s
        mixHash(sPart);
        mixKey(XWingJava.x25519SharedSecret(ephemeralPrivate, remoteStatic));         // se
        byte[] pqCiphertext = Arrays.copyOfRange(message, sPartLen, sPartLen + XWING_CT_SIZE);
        byte[] pqSecret = XWingJava.decapsulate(xwingDecapsulationKey, pqCiphertext); // pq
        mixKey(pqSecret);
        byte[] body = Arrays.copyOfRange(message, sPartLen + XWING_CT_SIZE, message.length);
        byte[] payload = decrypt(body);
        mixHash(body);
        split();
    }

    private void split() {
        byte[][] keys = Hkdf.deriveTwo(ck, new byte[0]);
        // Респондер: отправляет k2, принимает k1 (как IgnisHandshake.split у клиентов).
        sendingKey = keys[1];
        receivingKey = keys[0];
    }

    public boolean isReady() {
        return sendingKey != null && receivingKey != null;
    }

    /**
     * REST-ключ Ignis Cloud: HKDF-SHA256(ck, salt="ignis-rest-v1", info="", 32).
     * ck не мутируется split(), поэтому доступен и после хендшейка.
     */
    public byte[] exportRestKey() {
        if (!isReady()) {
            throw new IllegalStateException("noise: handshake not finished");
        }
        return Hkdf.hkdfSha256(ck, "ignis-rest-v1".getBytes(StandardCharsets.UTF_8), new byte[0], 32);
    }

    // ---- транспорт ----

    /** base64(nonce24 || ciphertext || tag) или null при ошибке. */
    public String sealToClient(String json) {
        byte[] sealed = XChaCha20Poly1305.seal(sendingKey, XChaCha20Poly1305.randomNonce24(), null,
                json.getBytes(StandardCharsets.UTF_8));
        if (sealed == null) {
            return null;
        }
        return Base64.getEncoder().encodeToString(sealed);
    }

    /** JSON из base64(nonce24 || ciphertext || tag); null при повреждённом фрейме. */
    public String openFromClient(String base64) {
        byte[] blob;
        try {
            blob = Base64.getDecoder().decode(base64);
        } catch (IllegalArgumentException e) {
            return null;
        }
        byte[] plain = XChaCha20Poly1305.open(receivingKey, blob, null);
        if (plain == null) {
            return null;
        }
        return new String(plain, StandardCharsets.UTF_8);
    }

    // ---- Noise примитивы ----

    private void mixHash(byte[] data) {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            digest.update(h);
            digest.update(data);
            h = digest.digest();
        } catch (Exception e) {
            throw new IllegalStateException("SHA-256 unavailable", e);
        }
    }

    private void mixKey(byte[] ikm) {
        byte[][] derived = Hkdf.deriveTwo(ck, ikm);
        ck = derived[0];
        cipherKey = derived[1];
        cipherNonce = 0;
    }

    private byte[] encrypt(byte[] plaintext) {
        if (cipherKey == null) {
            return plaintext.clone(); // keyless: только MixHash
        }
        byte[] nonce = nonce24(cipherNonce);
        byte[] sealed = XChaCha20Poly1305.sealWithNonce(cipherKey, nonce, h, plaintext);
        if (sealed == null) {
            throw new IllegalStateException("noise encrypt failed");
        }
        cipherNonce++;
        return sealed;
    }

    private byte[] decrypt(byte[] ciphertext) {
        if (cipherKey == null) {
            return ciphertext.clone();
        }
        byte[] nonce = nonce24(cipherNonce);
        byte[] plain = XChaCha20Poly1305.openWithNonce(cipherKey, nonce, h, ciphertext);
        if (plain == null) {
            throw new IllegalStateException("noise decrypt failed");
        }
        cipherNonce++;
        return plain;
    }

    /** 24-байтный nonce XChaCha: 16 нулей + LE64(n) — как у клиентов. */
    private static byte[] nonce24(long n) {
        byte[] nonce = new byte[24];
        for (int i = 0; i < 8; i++) {
            nonce[16 + i] = (byte) (n >>> (8 * i));
        }
        return nonce;
    }
}
