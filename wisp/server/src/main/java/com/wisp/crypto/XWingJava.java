package com.wisp.crypto;

import org.bouncycastle.crypto.agreement.X25519Agreement;
import org.bouncycastle.crypto.generators.MLKEMKeyPairGenerator;
import org.bouncycastle.crypto.kems.MLKEMExtractor;
import org.bouncycastle.crypto.kems.MLKEMGenerator;
import org.bouncycastle.crypto.params.MLKEMKeyGenerationParameters;
import org.bouncycastle.crypto.params.MLKEMParameters;
import org.bouncycastle.crypto.params.MLKEMPrivateKeyParameters;
import org.bouncycastle.crypto.params.MLKEMPublicKeyParameters;
import org.bouncycastle.crypto.params.X25519PrivateKeyParameters;
import org.bouncycastle.crypto.params.X25519PublicKeyParameters;

import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Arrays;

/**
 * XWing: гибридный пост-квантовый KEM (ML-KEM-768 + X25519, комбинатор SHA3-256,
 * draft-connolly-cfrg-xwing-kem). Форматы байтов совпадают с Wisp.Ignis (C#) и
 * @noble/post-quantum (web).
 */
public final class XWingJava {

    public static final int MLKEM_EK_SIZE = 1184;
    public static final int MLKEM_DK_SIZE = 2400;
    public static final int MLKEM_CT_SIZE = 1088;
    public static final int X25519_KEY_SIZE = 32;
    public static final int PUBLIC_KEY_SIZE = MLKEM_EK_SIZE + X25519_KEY_SIZE;   // 1216
    public static final int CIPHERTEXT_SIZE = MLKEM_CT_SIZE + X25519_KEY_SIZE;   // 1120
    public static final int DECAPSULATION_KEY_SIZE = MLKEM_DK_SIZE + X25519_KEY_SIZE + PUBLIC_KEY_SIZE; // 3648

    private static final SecureRandom RANDOM = new SecureRandom();

    private XWingJava() {
    }

    public record KeyPairBytes(byte[] publicKey, byte[] decapsulationKey) {
    }

    public record Encapsulation(byte[] sharedSecret, byte[] ciphertext) {
    }

    /** dk = ML-KEM dk || x25519 priv || publicKey (формат Wisp.Ignis). */
    public static KeyPairBytes generate() {
        MLKEMKeyPairGenerator gen = new MLKEMKeyPairGenerator();
        gen.init(new MLKEMKeyGenerationParameters(RANDOM, MLKEMParameters.ml_kem_768));
        org.bouncycastle.crypto.AsymmetricCipherKeyPair kp = gen.generateKeyPair();
        MLKEMPublicKeyParameters pub = (MLKEMPublicKeyParameters) kp.getPublic();
        MLKEMPrivateKeyParameters priv = (MLKEMPrivateKeyParameters) kp.getPrivate();

        byte[] xPrivate = x25519GeneratePrivate();
        byte[] xPublic = x25519PublicFromPrivate(xPrivate);

        byte[] mlkemPk = pub.getEncoded();
        // dk = развёрнутый приватный ключ FIPS 203 (2400 байт)
        byte[] mlkemDk = priv.getParametersWithFormat(MLKEMPrivateKeyParameters.EXPANDED_KEY).getEncoded();
        byte[] publicKey = new byte[PUBLIC_KEY_SIZE];
        System.arraycopy(mlkemPk, 0, publicKey, 0, MLKEM_EK_SIZE);
        System.arraycopy(xPublic, 0, publicKey, MLKEM_EK_SIZE, X25519_KEY_SIZE);

        
        byte[] decapsulationKey = new byte[DECAPSULATION_KEY_SIZE];
        System.arraycopy(mlkemDk, 0, decapsulationKey, 0, MLKEM_DK_SIZE);
        System.arraycopy(xPrivate, 0, decapsulationKey, MLKEM_DK_SIZE, X25519_KEY_SIZE);
        System.arraycopy(publicKey, 0, decapsulationKey, MLKEM_DK_SIZE + X25519_KEY_SIZE, PUBLIC_KEY_SIZE);
        return new KeyPairBytes(publicKey, decapsulationKey);
    }

    /** Инкапсуляция к чужому публичному ключу XWing. */
    public static Encapsulation encapsulate(byte[] peerPublicKey) {
        if (peerPublicKey == null || peerPublicKey.length != PUBLIC_KEY_SIZE) {
            throw new IllegalArgumentException("invalid XWing public key length");
        }
        byte[] mlkemEk = Arrays.copyOfRange(peerPublicKey, 0, MLKEM_EK_SIZE);
        byte[] peerXPublic = Arrays.copyOfRange(peerPublicKey, MLKEM_EK_SIZE, PUBLIC_KEY_SIZE);

        MLKEMPublicKeyParameters peerPub = new MLKEMPublicKeyParameters(MLKEMParameters.ml_kem_768, mlkemEk);
        MLKEMGenerator generator = new MLKEMGenerator(RANDOM);
        org.bouncycastle.crypto.SecretWithEncapsulation se = generator.generateEncapsulated(peerPub);
        byte[] ctM = se.getEncapsulation();
        byte[] ssM = se.getSecret();

        byte[] xPrivate = x25519GeneratePrivate();
        byte[] ctX = x25519PublicFromPrivate(xPrivate);
        byte[] ssX = x25519SharedSecret(xPrivate, peerXPublic);

        byte[] sharedSecret = combine(ssM, ssX, ctM, ctX, mlkemEk, peerXPublic);
        byte[] ciphertext = new byte[CIPHERTEXT_SIZE];
        System.arraycopy(ctM, 0, ciphertext, 0, MLKEM_CT_SIZE);
        System.arraycopy(ctX, 0, ciphertext, MLKEM_CT_SIZE, X25519_KEY_SIZE);
        return new Encapsulation(sharedSecret, ciphertext);
    }

    /** Декапсуляция шифротекста своим decapsulation key. */
    public static byte[] decapsulate(byte[] decapsulationKey, byte[] ciphertext) {
        if (decapsulationKey == null || decapsulationKey.length != DECAPSULATION_KEY_SIZE) {
            throw new IllegalArgumentException("invalid XWing decapsulation key length");
        }
        if (ciphertext == null || ciphertext.length != CIPHERTEXT_SIZE) {
            throw new IllegalArgumentException("invalid XWing ciphertext length");
        }
        byte[] mlkemDk = Arrays.copyOfRange(decapsulationKey, 0, MLKEM_DK_SIZE);
        byte[] xPrivate = Arrays.copyOfRange(decapsulationKey, MLKEM_DK_SIZE, MLKEM_DK_SIZE + X25519_KEY_SIZE);
        byte[] publicKey = Arrays.copyOfRange(decapsulationKey, MLKEM_DK_SIZE + X25519_KEY_SIZE, DECAPSULATION_KEY_SIZE);

        byte[] ctM = Arrays.copyOfRange(ciphertext, 0, MLKEM_CT_SIZE);
        byte[] ctX = Arrays.copyOfRange(ciphertext, MLKEM_CT_SIZE, CIPHERTEXT_SIZE);

        MLKEMPrivateKeyParameters priv = new MLKEMPrivateKeyParameters(MLKEMParameters.ml_kem_768, mlkemDk);
        MLKEMExtractor extractor = new MLKEMExtractor(priv);
        byte[] ssM = extractor.extractSecret(ctM);
        byte[] ssX = x25519SharedSecret(xPrivate, ctX);

        byte[] pkM = Arrays.copyOfRange(publicKey, 0, MLKEM_EK_SIZE);
        byte[] pkX = Arrays.copyOfRange(publicKey, MLKEM_EK_SIZE, PUBLIC_KEY_SIZE);
        return combine(ssM, ssX, ctM, ctX, pkM, pkX);
    }

    private static byte[] combine(byte[] ssM, byte[] ssX, byte[] ctM, byte[] ctX, byte[] pkM, byte[] pkX) {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA3-256");
            digest.update(ssM);
            digest.update(ssX);
            digest.update(ctM);
            digest.update(ctX);
            digest.update(pkM);
            digest.update(pkX);
            return digest.digest();
        } catch (Exception e) {
            throw new IllegalStateException("SHA3-256 unavailable", e);
        }
    }

    // ---- X25519 (BouncyCastle, raw 32-байтные ключи) ----

    public static byte[] x25519GeneratePrivate() {
        return new X25519PrivateKeyParameters(RANDOM).getEncoded();
    }

    public static byte[] x25519PublicFromPrivate(byte[] privateKey) {
        return new X25519PrivateKeyParameters(privateKey, 0).generatePublicKey().getEncoded();
    }

    public static byte[] x25519SharedSecret(byte[] privateKey, byte[] peerPublicKey) {
        X25519Agreement agreement = new X25519Agreement();
        agreement.init(new X25519PrivateKeyParameters(privateKey, 0));
        byte[] out = new byte[X25519_KEY_SIZE];
        agreement.calculateAgreement(new X25519PublicKeyParameters(peerPublicKey, 0), out, 0);
        return out;
    }
}
