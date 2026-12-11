package com.wisp.crypto;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import java.util.Arrays;

/** HKDF-SHA256 (RFC 5869), совместим с @noble/hashes hkdf на клиентах. */
public final class Hkdf {

    private Hkdf() {
    }

    public static byte[] hkdfSha256(byte[] ikm, byte[] salt, byte[] info, int length) {
        byte[] actualSalt = salt == null ? new byte[0] : salt;
        byte[] actualInfo = info == null ? new byte[0] : info;
        byte[] prk = hmacSha256(actualSalt, ikm);
        byte[] okm = new byte[length];
        byte[] t = new byte[0];
        int offset = 0;
        byte counter = 1;
        while (offset < length) {
            Mac mac = mac(prk);
            mac.update(t);
            mac.update(actualInfo);
            mac.update(counter);
            t = mac.doFinal();
            int chunk = Math.min(32, length - offset);
            System.arraycopy(t, 0, okm, offset, chunk);
            offset += chunk;
            counter++;
        }
        Arrays.fill(prk, (byte) 0);
        return okm;
    }

    /** Noise-style: два независимых 32-байтных ключа; okm = HKDF(ikm, salt, [], 64). */
    static byte[][] deriveTwo(byte[] ikm, byte[] salt) {
        byte[] okm = hkdfSha256(ikm, salt == null ? new byte[0] : salt, new byte[0], 64);
        return new byte[][]{Arrays.copyOfRange(okm, 0, 32), Arrays.copyOfRange(okm, 32, 64)};
    }

    private static byte[] hmacSha256(byte[] key, byte[] data) {
        // RFC 5869: пустой ключ HMAC = ключ из HashLen нулей (JCA пустой не принимает)
        byte[] actualKey = key == null || key.length == 0 ? new byte[32] : key;
        Mac mac = mac(actualKey);
        return mac.doFinal(data);
    }

    private static Mac mac(byte[] key) {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));
            return mac;
        } catch (Exception e) {
            throw new IllegalStateException("HmacSHA256 unavailable", e);
        }
    }
}
