package com.wisp.crypto;

import org.bouncycastle.crypto.engines.GOST3412_2015Engine;
import org.bouncycastle.crypto.modes.G3413CTRBlockCipher;
import org.bouncycastle.crypto.params.KeyParameter;
import org.bouncycastle.crypto.params.ParametersWithIV;

/** GOST R 34.12-2015 Kuznyechik in the GOST R 34.13-2015 CTR mode. */
public final class GostKuznyechik {

    public static final int NONCE_SIZE = 8;
    public static final int KEY_SIZE = 32;
    public static final int BLOCK_SIZE = 16;

    private GostKuznyechik() {
    }

    public static byte[] ctr(byte[] key, byte[] nonce, byte[] plaintext) {
        if (key == null || key.length != KEY_SIZE) {
            throw new IllegalArgumentException("Kuznyechik key must be 32 bytes");
        }
        if (nonce == null || nonce.length != NONCE_SIZE) {
            throw new IllegalArgumentException("Kuznyechik CTR nonce must be 8 bytes");
        }
        byte[] input = plaintext == null ? new byte[0] : plaintext;
        G3413CTRBlockCipher cipher = new G3413CTRBlockCipher(new GOST3412_2015Engine());
        cipher.init(true, new ParametersWithIV(new KeyParameter(key), nonce));
        byte[] output = new byte[input.length];
        int offset = 0;
        while (offset < input.length) {
            int processed = cipher.processBytes(input, offset, input.length - offset, output, offset);
            if (processed <= 0) throw new IllegalStateException("Kuznyechik CTR made no progress");
            offset += processed;
        }
        return output;
    }
}
