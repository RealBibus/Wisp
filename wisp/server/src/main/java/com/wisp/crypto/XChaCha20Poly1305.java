package com.wisp.crypto;

import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.GeneralSecurityException;
import java.security.SecureRandom;
import java.util.Arrays;

/**
 * XChaCha20-Poly1305 (draft-irtf-cfrg-xchacha): HChaCha20 подбирает подключ
 * из 16-байтного префикса nonce, дальше работает стандартный JCA
 * ChaCha20-Poly1305 (RFC 8439) с 12-байтным nonce = 0^4 || nonce[16..24].
 */
public final class XChaCha20Poly1305 {

    private static final byte[] SIGMA = {
            'e', 'x', 'p', 'a', 'n', 'd', ' ', '3', '2', '-', 'b', 'y', 't', 'e', ' ', 'k'
    };
    private static final SecureRandom RANDOM = new SecureRandom();

    private XChaCha20Poly1305() {
    }

    public static byte[] randomNonce24() {
        byte[] nonce = new byte[24];
        RANDOM.nextBytes(nonce);
        return nonce;
    }

    public static byte[] randomKey32() {
        byte[] key = new byte[32];
        RANDOM.nextBytes(key);
        return key;
    }

    /** Возвращает ciphertext || tag (без nonce) либо null при ошибке входных данных. */
    public static byte[] sealWithNonce(byte[] key, byte[] nonce24, byte[] aad, byte[] plaintext) {
        if (key == null || key.length != 32 || nonce24 == null || nonce24.length != 24) {
            return null;
        }
        try {
            byte[] subkey = hChaCha20(key, Arrays.copyOfRange(nonce24, 0, 16));
            byte[] shortNonce = new byte[12];
            System.arraycopy(nonce24, 16, shortNonce, 4, 8);
            Cipher cipher = Cipher.getInstance("ChaCha20-Poly1305");
            cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(subkey, "ChaCha20"),
                    new IvParameterSpec(shortNonce));
            if (aad != null && aad.length > 0) {
                cipher.updateAAD(aad);
            }
            return cipher.doFinal(plaintext == null ? new byte[0] : plaintext);
        } catch (GeneralSecurityException e) {
            return null;
        }
    }

    /** Возвращает nonce || ciphertext || tag либо null при ошибке входных данных. */
    public static byte[] seal(byte[] key, byte[] nonce24, byte[] aad, byte[] plaintext) {
        byte[] sealed = sealWithNonce(key, nonce24, aad, plaintext);
        if (sealed == null) {
            return null;
        }
        byte[] out = new byte[24 + sealed.length];
        System.arraycopy(nonce24, 0, out, 0, 24);
        System.arraycopy(sealed, 0, out, 24, sealed.length);
        return out;
    }

    /** Ожидает ciphertext || tag (nonce передаётся отдельно); null при повреждённом теге/формате. */
    public static byte[] openWithNonce(byte[] key, byte[] nonce24, byte[] aad, byte[] sealed) {
        if (key == null || key.length != 32 || nonce24 == null || nonce24.length != 24
                || sealed == null || sealed.length < 16) {
            return null;
        }
        try {
            byte[] subkey = hChaCha20(key, Arrays.copyOfRange(nonce24, 0, 16));
            byte[] shortNonce = new byte[12];
            System.arraycopy(nonce24, 16, shortNonce, 4, 8);
            Cipher cipher = Cipher.getInstance("ChaCha20-Poly1305");
            cipher.init(Cipher.DECRYPT_MODE, new SecretKeySpec(subkey, "ChaCha20"),
                    new IvParameterSpec(shortNonce));
            if (aad != null && aad.length > 0) {
                cipher.updateAAD(aad);
            }
            return cipher.doFinal(sealed);
        } catch (GeneralSecurityException e) {
            return null;
        }
    }

    /** Ожидает nonce || ciphertext || tag; null при повреждённом теге/формате. */
    public static byte[] open(byte[] key, byte[] sealed, byte[] aad) {
        if (key == null || key.length != 32 || sealed == null || sealed.length < 24 + 16) {
            return null;
        }
        byte[] nonce24 = Arrays.copyOfRange(sealed, 0, 24);
        byte[] ciphertext = Arrays.copyOfRange(sealed, 24, sealed.length);
        return openWithNonce(key, nonce24, aad, ciphertext);
    }

    /** HChaCha20: 32-байтный ключ + 16-байтный nonce -> 32-байтный подключ. */
    static byte[] hChaCha20(byte[] key, byte[] nonce16) {
        int[] state = initialState(key, nonce16);
        int[] working = state.clone();
        for (int round = 0; round < 10; round++) {
            quarterRound(working, 0, 4, 8, 12);
            quarterRound(working, 1, 5, 9, 13);
            quarterRound(working, 2, 6, 10, 14);
            quarterRound(working, 3, 7, 11, 15);
            quarterRound(working, 0, 5, 10, 15);
            quarterRound(working, 1, 6, 11, 12);
            quarterRound(working, 2, 7, 8, 13);
            quarterRound(working, 3, 4, 9, 14);
        }
        ByteBuffer out = ByteBuffer.allocate(32).order(ByteOrder.LITTLE_ENDIAN);
        for (int i = 0; i < 4; i++) {
            out.putInt(working[i]);
        }
        for (int i = 12; i < 16; i++) {
            out.putInt(working[i]);
        }
        return out.array();
    }

    private static int[] initialState(byte[] key, byte[] nonce16) {
        ByteBuffer buf = ByteBuffer.allocate(64).order(ByteOrder.LITTLE_ENDIAN);
        buf.put(SIGMA);
        buf.put(key);
        buf.put(nonce16);
        buf.position(0);
        int[] state = new int[16];
        for (int i = 0; i < 16; i++) {
            state[i] = buf.getInt();
        }
        return state;
    }

    private static void quarterRound(int[] x, int a, int b, int c, int d) {
        x[a] += x[b];
        x[d] = Integer.rotateLeft(x[d] ^ x[a], 16);
        x[c] += x[d];
        x[b] = Integer.rotateLeft(x[b] ^ x[c], 12);
        x[a] += x[b];
        x[d] = Integer.rotateLeft(x[d] ^ x[a], 8);
        x[c] += x[d];
        x[b] = Integer.rotateLeft(x[b] ^ x[c], 7);
    }
}
