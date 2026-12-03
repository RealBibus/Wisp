package com.goping.media;

import com.goping.config.AppProperties;
import com.goping.domain.User;
import com.goping.repository.UserRepository;
import org.springframework.stereotype.Component;

import javax.imageio.ImageIO;
import java.awt.Color;
import java.awt.Font;
import java.awt.FontMetrics;
import java.awt.GradientPaint;
import java.awt.Graphics2D;
import java.awt.RenderingHints;
import java.awt.geom.Path2D;
import java.awt.image.BufferedImage;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.nio.file.StandardCopyOption;
import java.security.SecureRandom;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Generates a real PNG for every user when the account is created.
 *
 * <p>The color is assigned once at registration and stored in users.avatar_color,
 * so every client downloads the exact same image. Favorites has its own fixed
 * server-generated bookmark image. The result is exposed through a separate DTO
 * field and is never written to users.avatar_path, which keeps the existing
 * "delete avatar -> avatarUrl is null" contract intact.</p>
 */
@Component
public class DefaultAvatarService {

    private static final int SIZE = 128;
    private static final String PUBLIC_PREFIX = "/media/avatars/default/";
    private static final String FAVORITES_FILE = "favorites-v3.png";
    private static final Color[] BACKGROUNDS = {
            new Color(88, 101, 242),
            new Color(35, 165, 90),
            new Color(31, 149, 208),
            new Color(219, 115, 58),
            new Color(145, 87, 205),
            new Color(194, 69, 97)
    };
    private static final Color FAVORITES_TOP = new Color(47, 166, 224);
    private static final Color FAVORITES_BOTTOM = new Color(27, 122, 184);
    private static final Color FAVORITES_ICON = new Color(255, 255, 255);

    private final Path directory;
    private final String publicBaseUrl;
    private final UserRepository users;
    private final SecureRandom random = new SecureRandom();
    private final Map<String, String> urls = new ConcurrentHashMap<>();

    public DefaultAvatarService(AppProperties properties, UserRepository users) throws IOException {
        Path uploadRoot = Paths.get(properties.uploadDir()).toAbsolutePath().normalize();
        this.directory = uploadRoot.resolve("avatars").resolve("default");
        this.publicBaseUrl = properties.publicBaseUrl() == null ? "" : properties.publicBaseUrl();
        this.users = users;
        Files.createDirectories(directory);
    }

    /** Random palette index assigned once when a user is registered. */
    public int randomColor() {
        return random.nextInt(BACKGROUNDS.length);
    }

    /** Creates the PNG immediately at registration; later calls reuse the file. */
    public String generateForUser(User user) {
        return urlFor(user);
    }

    /** Returns the stable public URL of the generated initial PNG for a user. */
    public String urlFor(User user) {
        int colorIndex = colorIndex(user);
        String file = "user-" + user.id() + "-" + colorIndex + ".png";
        int codePoint = initialCodePoint(user.nickname(), user.username());
        return urls.computeIfAbsent(file, key -> generateInitial(key, codePoint, colorIndex));
    }

    /** Legacy fallback for records without a peer user id. */
    public String urlFor(String displayName, String fallback) {
        String value = firstNonBlank(displayName, fallback);
        int codePoint = value.isEmpty() ? '?' : Character.toUpperCase(value.codePointAt(0));
        int colorIndex = Math.floorMod(Integer.toString(codePoint).hashCode(), BACKGROUNDS.length);
        String file = "named-" + keyFor(codePoint) + "-" + colorIndex + ".png";
        return urls.computeIfAbsent(file, key -> generateInitial(key, codePoint, colorIndex));
    }

    /** The server-owned image used by every Favorites row and thread header. */
    public String favoritesUrl() {
        return urls.computeIfAbsent(FAVORITES_FILE, this::generateFavorites);
    }

    private int colorIndex(User user) {
        Integer stored = user.avatarColor();
        if (stored != null && stored >= 0 && stored < BACKGROUNDS.length) {
            return stored;
        }
        int derived = Math.floorMod(user.id().toString().hashCode(), BACKGROUNDS.length);
        try {
            users.assignAvatarColor(user.id(), derived);
        } catch (RuntimeException ignored) {
            // A legacy row must never break an API response; the derived color is still stable.
        }
        return derived;
    }

    private String generateInitial(String file, int codePoint, int colorIndex) {
        Path target = directory.resolve(file);
        try {
            if (!Files.exists(target)) {
                BufferedImage image = new BufferedImage(SIZE, SIZE, BufferedImage.TYPE_INT_ARGB);
                Graphics2D g = image.createGraphics();
                try {
                    g.setColor(BACKGROUNDS[colorIndex]);
                    g.fillRect(0, 0, SIZE, SIZE);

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
                writePng(image, target, file);
            }
        } catch (IOException e) {
            // A failed glyph image should never break an API response; clients keep their text fallback.
        }
        return publicBaseUrl + PUBLIC_PREFIX + file;
    }

    private String generateFavorites(String file) {
        Path target = directory.resolve(file);
        try {
            if (!Files.exists(target)) {
                BufferedImage image = new BufferedImage(SIZE, SIZE, BufferedImage.TYPE_INT_ARGB);
                Graphics2D g = image.createGraphics();
                try {
                    // Light blue tile with a slightly deeper bottom, like the original look.
                    g.setPaint(new GradientPaint(0, 0, FAVORITES_TOP, 0, SIZE, FAVORITES_BOTTOM));
                    g.fillRect(0, 0, SIZE, SIZE);
                    g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
                    g.setColor(FAVORITES_ICON);
                    // Same bookmark as before, slightly smaller and with rounded top corners.
                    double left = 47;
                    double right = 81;
                    double top = 34;
                    double bottom = 95;
                    double notch = 81;
                    double radius = 5;
                    Path2D.Double bookmark = new Path2D.Double();
                    bookmark.moveTo(left + radius, top);
                    bookmark.lineTo(right - radius, top);
                    bookmark.quadTo(right, top, right, top + radius);
                    bookmark.lineTo(right, bottom);
                    bookmark.lineTo(64, notch);
                    bookmark.lineTo(left, bottom);
                    bookmark.lineTo(left, top + radius);
                    bookmark.quadTo(left, top, left + radius, top);
                    bookmark.closePath();
                    g.fill(bookmark);
                } finally {
                    g.dispose();
                }
                writePng(image, target, file);
            }
        } catch (IOException e) {
            // Keep the same non-fatal behavior as generated initials.
        }
        return publicBaseUrl + PUBLIC_PREFIX + file;
    }

    private void writePng(BufferedImage image, Path target, String file) throws IOException {
        Path temp = Files.createTempFile(directory, file.replace(".png", "-"), ".tmp");
        try {
            ImageIO.write(image, "png", temp.toFile());
            Files.move(temp, target, StandardCopyOption.REPLACE_EXISTING);
        } finally {
            Files.deleteIfExists(temp);
        }
    }

    private static int initialCodePoint(String displayName, String fallback) {
        String value = firstNonBlank(displayName, fallback);
        return value.isEmpty() ? '?' : Character.toUpperCase(value.codePointAt(0));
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

    private static String firstNonBlank(String first, String fallback) {
        if (first != null && !first.isBlank()) return first.trim();
        if (fallback != null && !fallback.isBlank()) return fallback.trim();
        return "?";
    }
}
