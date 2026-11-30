package com.goping.media;

import com.goping.config.AppProperties;
import org.springframework.stereotype.Component;

import javax.imageio.ImageIO;
import java.awt.Color;
import java.awt.Font;
import java.awt.FontMetrics;
import java.awt.Graphics2D;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.nio.file.StandardCopyOption;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Generates a deterministic PNG with the initial letter for users without an avatar.
 *
 * <p>The glyph rule lives here so every client shows the same image. The result is
 * exposed through a separate DTO field and is never written to users.avatar_path,
 * which keeps the existing "delete avatar -> avatarUrl is null" contract intact.
 */
@Component
public class DefaultAvatarService {

    private static final int SIZE = 128;
    private static final String PUBLIC_PREFIX = "/media/avatars/default/";
    private static final Color[] BACKGROUNDS = {
            new Color(88, 101, 242),
            new Color(35, 165, 90),
            new Color(31, 149, 208),
            new Color(219, 115, 58),
            new Color(145, 87, 205),
            new Color(194, 69, 97)
    };

    private final Path directory;
    private final String publicBaseUrl;
    private final Map<String, String> urls = new ConcurrentHashMap<>();

    public DefaultAvatarService(AppProperties properties) throws IOException {
        Path uploadRoot = Paths.get(properties.uploadDir()).toAbsolutePath().normalize();
        this.directory = uploadRoot.resolve("avatars").resolve("default");
        this.publicBaseUrl = properties.publicBaseUrl() == null ? "" : properties.publicBaseUrl();
        Files.createDirectories(directory);
    }

    /** Returns the public URL of the generated initial PNG for the given display name. */
    public String urlFor(String displayName, String fallback) {
        String value = firstNonBlank(displayName, fallback);
        int codePoint = value.isEmpty() ? '?' : Character.toUpperCase(value.codePointAt(0));
        String key = keyFor(codePoint);
        return urls.computeIfAbsent(key, this::generate);
    }

    private String generate(String key) {
        String path = PUBLIC_PREFIX + key + ".png";
        Path target = directory.resolve(key + ".png");
        try {
            if (!Files.exists(target)) {
                BufferedImage image = new BufferedImage(SIZE, SIZE, BufferedImage.TYPE_INT_ARGB);
                Graphics2D g = image.createGraphics();
                try {
                    int colorIndex = Math.floorMod(key.hashCode(), BACKGROUNDS.length);
                    g.setColor(BACKGROUNDS[colorIndex]);
                    g.fillRect(0, 0, SIZE, SIZE);

                    int codePoint = codePointFromKey(key);
                    String glyph = new String(Character.toChars(codePoint));
                    Font font = new Font("Segoe UI", Font.BOLD, 68);
                    if (!font.canDisplay(codePoint)) {
                        font = new Font(Font.SANS_SERIF, Font.BOLD, 68);
                    }
                    g.setFont(font);
                    g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
                    g.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON);
                    g.setColor(Color.WHITE);
                    FontMetrics metrics = g.getFontMetrics();
                    int x = (SIZE - metrics.stringWidth(glyph)) / 2;
                    int y = (SIZE - metrics.getHeight()) / 2 + metrics.getAscent();
                    g.drawString(glyph, x, y);
                } finally {
                    g.dispose();
                }

                Path temp = Files.createTempFile(directory, key + "-", ".tmp");
                try {
                    ImageIO.write(image, "png", temp.toFile());
                    Files.move(temp, target, StandardCopyOption.REPLACE_EXISTING);
                } finally {
                    Files.deleteIfExists(temp);
                }
            }
        } catch (IOException e) {
            // A failed glyph image should never break an API response; clients keep their text fallback.
        }
        return publicBaseUrl + path;
    }

    /** Safe URL key: uppercase ASCII stays readable, other code points use their hex value. */
    private static String keyFor(int codePoint) {
        if (codePoint >= 'A' && codePoint <= 'Z' || codePoint >= '0' && codePoint <= '9') {
            return Character.toString(codePoint);
        }
        if (Character.isLetterOrDigit(codePoint)) {
            return "u" + Integer.toHexString(codePoint);
        }
        return "?";
    }

    private static int codePointFromKey(String key) {
        if (key.equals("?")) return '?';
        if (key.startsWith("u")) {
            try {
                return Integer.parseInt(key.substring(1), 16);
            } catch (NumberFormatException ignored) {
                return '?';
            }
        }
        return key.isEmpty() ? '?' : key.codePointAt(0);
    }

    private static String firstNonBlank(String first, String fallback) {
        if (first != null && !first.isBlank()) return first.trim();
        if (fallback != null && !fallback.isBlank()) return fallback.trim();
        return "?";
    }
}
