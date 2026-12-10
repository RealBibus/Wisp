package com.wisp.crypto;

import com.wisp.config.AppProperties;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Component;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.security.GeneralSecurityException;
import java.util.Base64;

/**
 * Корневой ключ сервера (MasterKey): 32 байта, из WISP_MASTER_KEY (hex/base64)
 * либо файла data/master.key рядом с БД; при отсутствии генерируется при первом старте.
 */
@Component
public class MasterKeyProvider {

    private static final Logger log = LoggerFactory.getLogger(MasterKeyProvider.class);
    public static final String ENV_NAME = "WISP_MASTER_KEY";

    private final byte[] masterKey;

    public MasterKeyProvider(AppProperties properties) {
        this.masterKey = load(properties.databasePath());
    }

    public byte[] masterKey() {
        return masterKey.clone();
    }

    private static byte[] load(String databasePath) {
        String env = System.getenv(ENV_NAME);
        if (env != null && !env.isBlank()) {
            byte[] decoded = decode(env.strip());
            if (decoded != null && decoded.length == 32) {
                log.info("MasterKey загружен из переменной окружения {}", ENV_NAME);
                return decoded;
            }
            throw new IllegalStateException(ENV_NAME + " задан, но не является 32-байтным hex/base64 ключом");
        }

        Path dbPath = Paths.get(databasePath == null || databasePath.isBlank() ? "./data/wisp.db" : databasePath)
                .toAbsolutePath().normalize();
        Path keyFile = dbPath.getParent() == null ? Paths.get("./data/master.key") : dbPath.getParent().resolve("master.key");
        if (Files.exists(keyFile)) {
            try {
                String content = Files.readString(keyFile, StandardCharsets.US_ASCII).strip();
                byte[] decoded = decode(content);
                if (decoded != null && decoded.length == 32) {
                    log.info("MasterKey загружен из {}", keyFile);
                    return decoded;
                }
                throw new IllegalStateException("Файл " + keyFile + " не содержит 32-байтный hex/base64 ключ");
            } catch (IOException e) {
                throw new IllegalStateException("Не удалось прочитать " + keyFile, e);
            }
        }

        byte[] generated = XChaCha20Poly1305.randomKey32();
        try {
            Files.createDirectories(keyFile.getParent());
            Files.writeString(keyFile, hex(generated) + "\n", StandardCharsets.US_ASCII);
            log.warn("MasterKey сгенерирован и сохранён в {}. Потеря файла означает потерю всех wrapped-ключей.", keyFile);
        } catch (IOException e) {
            throw new IllegalStateException("Не удалось сохранить master key в " + keyFile, e);
        }
        return generated;
    }

    private static byte[] decode(String value) {
        try {
            return hexToBytes(value);
        } catch (IllegalArgumentException ignored) {
            // не hex — пробуем base64
        }
        try {
            return Base64.getDecoder().decode(value);
        } catch (IllegalArgumentException e) {
            return null;
        }
    }

    private static String hex(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) {
            sb.append(Character.forDigit((b >> 4) & 0xF, 16)).append(Character.forDigit(b & 0xF, 16));
        }
        return sb.toString();
    }

    private static byte[] hexToBytes(String value) {
        if (value.length() % 2 != 0) {
            throw new IllegalArgumentException("odd hex length");
        }
        byte[] out = new byte[value.length() / 2];
        for (int i = 0; i < out.length; i++) {
            out[i] = (byte) Integer.parseInt(value.substring(i * 2, i * 2 + 2), 16);
        }
        return out;
    }
}
