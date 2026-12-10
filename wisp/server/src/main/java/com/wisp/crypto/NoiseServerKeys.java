package com.wisp.crypto;

import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.node.ObjectNode;
import com.wisp.config.AppProperties;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Component;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.Base64;

/**
 * Статические ключи сервера для Noise-канала клиент↔сервер:
 * X25519 + XWing (ML-KEM-768). Генерируются при первом старте,
 * хранятся в data/noise-server.json рядом с БД.
 */
@Component
public class NoiseServerKeys {

    private static final Logger log = LoggerFactory.getLogger(NoiseServerKeys.class);

    private final byte[] x25519Private;
    private final byte[] x25519Public;
    private final byte[] xwingPublic;
    private final byte[] xwingDecapsulationKey;

    public NoiseServerKeys(AppProperties properties) {
        Path file = keyFile(properties.databasePath());
        byte[][] loaded = load(file);
        if (loaded != null) {
            x25519Private = loaded[0];
            x25519Public = loaded[1];
            xwingPublic = loaded[2];
            xwingDecapsulationKey = loaded[3];
        } else {
            byte[] pair = XWingJava.x25519GeneratePrivate();
            byte[] pub = XWingJava.x25519PublicFromPrivate(pair);
            XWingJava.KeyPairBytes xwing = XWingJava.generate();
            x25519Private = pair;
            x25519Public = pub;
            xwingPublic = xwing.publicKey();
            xwingDecapsulationKey = xwing.decapsulationKey();
            save(file);
            log.warn("Noise-ключи сервера сгенерированы и сохранены в {}", file);
        }
    }

    public byte[] x25519Public() {
        return x25519Public.clone();
    }

    public byte[] xwingPublicKey() {
        return xwingPublic.clone();
    }

    public NoiseTransport newTransport() {
        return new NoiseTransport(x25519Private, x25519Public, xwingDecapsulationKey);
    }

    private static Path keyFile(String databasePath) {
        Path dbPath = Paths.get(databasePath == null || databasePath.isBlank() ? "./data/wisp.db" : databasePath)
                .toAbsolutePath().normalize();
        return dbPath.getParent() == null
                ? Paths.get("./data/noise-server.json")
                : dbPath.getParent().resolve("noise-server.json");
    }

    private static byte[][] load(Path file) {
        if (!Files.exists(file)) {
            return null;
        }
        try {
            ObjectNode node = (ObjectNode) new ObjectMapper().readTree(file.toFile());
            byte[] priv = Base64.getDecoder().decode(node.path("x25519Private").asText(""));
            byte[] pub = Base64.getDecoder().decode(node.path("x25519Public").asText(""));
            byte[] xwingPub = Base64.getDecoder().decode(node.path("xwingPublic").asText(""));
            byte[] xwingDk = Base64.getDecoder().decode(node.path("xwingDecapsulationKey").asText(""));
            if (priv.length != 32 || pub.length != 32
                    || xwingPub.length != XWingJava.PUBLIC_KEY_SIZE
                    || xwingDk.length != XWingJava.DECAPSULATION_KEY_SIZE) {
                log.error("noise-server.json повреждён, ключи будут перегенерированы");
                return null;
            }
            return new byte[][]{priv, pub, xwingPub, xwingDk};
        } catch (IOException | IllegalArgumentException e) {
            log.error("Не удалось прочитать {}: ключи будут перегенерированы", file);
            return null;
        }
    }

    private void save(Path file) {
        try {
            if (file.getParent() != null) {
                Files.createDirectories(file.getParent());
            }
            ObjectMapper mapper = new ObjectMapper();
            ObjectNode node = mapper.createObjectNode();
            node.put("x25519Private", Base64.getEncoder().encodeToString(x25519Private));
            node.put("x25519Public", Base64.getEncoder().encodeToString(x25519Public));
            node.put("xwingPublic", Base64.getEncoder().encodeToString(xwingPublic));
            node.put("xwingDecapsulationKey", Base64.getEncoder().encodeToString(xwingDecapsulationKey));
            Files.writeString(file, mapper.writeValueAsString(node) + "\n", StandardCharsets.UTF_8);
        } catch (IOException e) {
            throw new IllegalStateException("Не удалось сохранить noise-ключи сервера в " + file, e);
        }
    }
}
