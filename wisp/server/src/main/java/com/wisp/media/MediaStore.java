package com.wisp.media;

import com.wisp.config.AppProperties;
import com.wisp.config.LiveLimits;
import com.wisp.error.ApiException;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Component;
import org.springframework.web.multipart.MultipartFile;

import javax.imageio.ImageIO;
import javax.imageio.ImageReader;
import javax.imageio.stream.ImageInputStream;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.time.YearMonth;
import java.time.ZoneOffset;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;




@Component
public class MediaStore {

    public static final String MEDIA_PREFIX = "/media/avatars/";
    public static final String BANNER_PREFIX = "/media/banners/";
    public static final String VOICE_PREFIX = "/media/voice/";
    public static final String CHAT_MEDIA_PREFIX = "/media/media/";

    /**
     * Конверт шифрованного блоба: MAGIC + nonce24 + ct||tag (XChaCha20-Poly1305, ChatKey чата).
     */
    public static final byte[] SEALED_MAGIC = new byte[]{'I', 'G', 'C', '1'};
    private static final int NONCE_LEN = 24;

    private static final Map<String, String> MEDIA_TYPES = mediaTypes();

    private final Path uploadRoot;
    private final Path avatarsDir;
    private final Path bannersDir;
    private final Path voiceDir;
    private final Path chatMediaDir;
    private final String publicBaseUrl;
    private final long maxBytes;
    private final long maxBannerBytes;
    private final LiveLimits limits;
    private final com.wisp.service.ChatKeysService chatKeys;
    /** Ключ шифрования аватаров/баннеров на диске: HKDF(MasterKey, "ignis-static-v1"). */
    private final byte[] staticKey;

    public record StoredMedia(String path, String fileName, long sizeBytes, String mime, Path absolutePath) {
    }

    public MediaStore(AppProperties properties, LiveLimits limits,
                      com.wisp.service.ChatKeysService chatKeys,
                      com.wisp.crypto.MasterKeyProvider masterKeyProvider) throws IOException {
        this.uploadRoot = Paths.get(properties.uploadDir()).toAbsolutePath().normalize();
        this.avatarsDir = uploadRoot.resolve("avatars");
        this.bannersDir = uploadRoot.resolve("banners");
        this.voiceDir = uploadRoot.resolve("voice");
        this.chatMediaDir = uploadRoot.resolve("media");
        this.publicBaseUrl = properties.publicBaseUrl();
        this.maxBytes = properties.maxAvatarBytes();
        this.maxBannerBytes = properties.maxBannerBytes();
        this.limits = limits;
        this.chatKeys = chatKeys;
        this.staticKey = com.wisp.crypto.Hkdf.hkdfSha256(
                masterKeyProvider.masterKey(),
                "ignis-static-v1".getBytes(java.nio.charset.StandardCharsets.US_ASCII),
                new byte[0], 32);
        Files.createDirectories(avatarsDir);
        Files.createDirectories(bannersDir);
        Files.createDirectories(voiceDir);
        Files.createDirectories(chatMediaDir);
    }


    public Path chatMediaDir() {
        return chatMediaDir;
    }

    public Path voiceDir() {
        return voiceDir;
    }

    public Path avatarsDir() {
        return avatarsDir;
    }

    public Path bannersDir() {
        return bannersDir;
    }

    public String resourceLocation() {        return uploadRoot.toUri().toString();
    }




    public String saveAvatar(MultipartFile file) throws IOException {
        if (file == null || file.isEmpty()) {
            throw unsupported();
        }
        if (file.getSize() > maxBytes) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "AVATAR_TOO_LARGE", "Файл слишком большой");
        }

        byte[] bytes = file.getBytes();
        if (bytes.length == 0) {
            throw unsupported();
        }
        if (bytes.length > maxBytes) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "AVATAR_TOO_LARGE", "Файл слишком большой");
        }

        String extension = inspectImage(bytes);
        String fileName = UUID.randomUUID() + extension;
        writeStatic(avatarsDir, fileName, bytes);
        return MEDIA_PREFIX + fileName;
    }


    public String saveAvatarBytes(byte[] bytes) throws IOException {
        if (bytes == null || bytes.length == 0) {
            throw unsupported();
        }
        if (bytes.length > maxBytes) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "AVATAR_TOO_LARGE", "Файл слишком большой");
        }
        String extension = inspectImage(bytes);
        if (extension.isEmpty()) {
            throw unsupported();
        }
        String fileName = UUID.randomUUID() + extension;
        writeStatic(avatarsDir, fileName, bytes);
        return MEDIA_PREFIX + fileName;
    }

    public String saveBanner(MultipartFile file) throws IOException {
        if (file == null || file.isEmpty()) {
            throw unsupported();
        }
        if (file.getSize() > maxBannerBytes) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "BANNER_TOO_LARGE", "Файл слишком большой");
        }

        byte[] bytes = file.getBytes();
        if (bytes.length == 0) {
            throw unsupported();
        }
        if (bytes.length > maxBannerBytes) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "BANNER_TOO_LARGE", "Файл слишком большой");
        }

        String extension = inspectBanner(bytes, file.getOriginalFilename(), file.getContentType());
        String fileName = UUID.randomUUID() + extension;
        writeStatic(bannersDir, fileName, bytes);
        return BANNER_PREFIX + fileName;
    }


    public String saveVoice(MultipartFile file, java.util.UUID chatId) throws IOException {
        if (file == null || file.isEmpty()) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_VOICE", "Голосовое сообщение пустое");
        }
        long fileLimit = limits.get().maxFileBytes();
        if (file.getSize() > fileLimit) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "VOICE_TOO_LARGE", "Голосовое сообщение слишком большое");
        }
        if (file.getSize() == 0 || file.getSize() > fileLimit) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_VOICE", "Голосовое сообщение пустое или слишком большое");
        }

        String name = file.getOriginalFilename() == null ? "" : file.getOriginalFilename().toLowerCase(Locale.ROOT);
        String contentType = file.getContentType() == null ? "" : file.getContentType().toLowerCase(Locale.ROOT);
        String ext = voiceExtension(name, contentType);
        if (ext == null) {
            throw new ApiException(HttpStatus.UNSUPPORTED_MEDIA_TYPE, "UNSUPPORTED_MEDIA_TYPE",
                    "Поддерживаются голосовые файлы webm, ogg, mp3, wav, m4a, mp4");
        }

        String fileName = UUID.randomUUID() + ext;
        writeSealed(voiceDir.resolve(fileName), file.getBytes(), chatId);
        return VOICE_PREFIX + fileName;
    }


    public StoredMedia saveMedia(MultipartFile file, java.util.UUID chatId) throws IOException {
        if (file == null || file.isEmpty()) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_MEDIA", "Файл пустой");
        }
        long fileLimit = limits.get().maxFileBytes();
        if (file.getSize() > fileLimit) {
            throw new ApiException(HttpStatus.PAYLOAD_TOO_LARGE, "FILE_TOO_LARGE", "Файл слишком большой");
        }
        String originalName = file.getOriginalFilename() == null ? "" : file.getOriginalFilename();
        String extension = safeExtension(originalName);
        if (extension.isEmpty()) extension = "bin";
        String mime = MEDIA_TYPES.getOrDefault(extension, "application/octet-stream");

        YearMonth month = YearMonth.now(ZoneOffset.UTC);
        String folder = String.format(Locale.ROOT, "%04d/%02d", month.getYear(), month.getMonthValue());
        Path targetDir = chatMediaDir.resolve(folder.replace('/', java.io.File.separatorChar));
        Files.createDirectories(targetDir);
        String fileName = UUID.randomUUID() + "." + extension;
        Path target = targetDir.resolve(fileName);

        writeSealed(target, file.getBytes(), chatId);
        long sizeBytes = Files.size(target);
        return new StoredMedia(CHAT_MEDIA_PREFIX + folder + "/" + fileName,
                safeFileName(originalName), sizeBytes, mime, target);
    }

    public void deleteMedia(StoredMedia media) {
        if (media == null) return;
        try {
            Files.deleteIfExists(media.absolutePath());
            Files.deleteIfExists(sidecarPath(media.absolutePath()));
        } catch (IOException ignored) {

        }
    }

    /**
     * Шифрует блоб ChatKey'ом чата и пишет его с sidecar-файлом, в котором
     * хранится chatId (нужен при отдаче, чтобы выбрать ключ расшифровки).
     */
    private void writeSealed(Path target, byte[] plaintext, java.util.UUID chatId) throws IOException {
        byte[] sealed = chatKeys.sealBytes(chatId, plaintext);
        byte[] nonce = com.wisp.crypto.XChaCha20Poly1305.randomNonce24();
        byte[] blob = new byte[SEALED_MAGIC.length + NONCE_LEN + sealed.length];
        System.arraycopy(SEALED_MAGIC, 0, blob, 0, SEALED_MAGIC.length);
        System.arraycopy(nonce, 0, blob, SEALED_MAGIC.length, NONCE_LEN);
        System.arraycopy(sealed, 0, blob, SEALED_MAGIC.length + NONCE_LEN, sealed.length);
        Files.write(target, blob);
        Files.writeString(sidecarPath(target), chatId.toString());
    }

    /** Шифрует публичный статический блоб (аватар/баннер) ключом из MasterKey. */
    private void writeStatic(Path dir, String fileName, byte[] plaintext) throws IOException {
        byte[] sealed = com.wisp.crypto.XChaCha20Poly1305.seal(
                staticKey, com.wisp.crypto.XChaCha20Poly1305.randomNonce24(),
                ("static:" + dir.getFileName()).getBytes(java.nio.charset.StandardCharsets.US_ASCII),
                plaintext);
        byte[] nonce = com.wisp.crypto.XChaCha20Poly1305.randomNonce24();
        byte[] blob = new byte[SEALED_MAGIC.length + NONCE_LEN + sealed.length];
        System.arraycopy(SEALED_MAGIC, 0, blob, 0, SEALED_MAGIC.length);
        System.arraycopy(nonce, 0, blob, SEALED_MAGIC.length, NONCE_LEN);
        System.arraycopy(sealed, 0, blob, SEALED_MAGIC.length + NONCE_LEN, sealed.length);
        Files.write(dir.resolve(fileName), blob);
    }

    /**
     * Читает блоб и расшифровывает, если он в конверте IGC1.
     * Старые файлы (до шифрования медиа) и повреждённые возвращаются как есть/null.
     */
    public byte[] readUnsealed(Path file) {
        try {
            byte[] blob = Files.readAllBytes(file);
            if (!startsWith(blob, SEALED_MAGIC)) {
                return blob;
            }
            if (blob.length < SEALED_MAGIC.length + NONCE_LEN + 16) {
                return null;
            }
            String chatId = null;
            Path sidecar = sidecarPath(file);
            if (Files.exists(sidecar)) {
                chatId = Files.readString(sidecar).strip();
            }
            if (chatId == null || chatId.isBlank()) {
                return null;
            }
            byte[] nonce = new byte[NONCE_LEN];
            System.arraycopy(blob, SEALED_MAGIC.length, nonce, 0, NONCE_LEN);
            byte[] sealed = new byte[blob.length - SEALED_MAGIC.length - NONCE_LEN];
            System.arraycopy(blob, SEALED_MAGIC.length + NONCE_LEN, sealed, 0, sealed.length);
            return chatKeys.openBytes(java.util.UUID.fromString(chatId), sealed);
        } catch (Exception e) {
            return null;
        }
    }

    /** Расшифровывает статический блоб (аватар/баннер); старые открытые файлы — как есть. */
    public byte[] readUnsealedStatic(Path file) {
        try {
            byte[] blob = Files.readAllBytes(file);
            if (!startsWith(blob, SEALED_MAGIC)) {
                return blob;
            }
            if (blob.length < SEALED_MAGIC.length + NONCE_LEN + 16) {
                return null;
            }
            byte[] nonce = new byte[NONCE_LEN];
            System.arraycopy(blob, SEALED_MAGIC.length, nonce, 0, NONCE_LEN);
            byte[] sealed = new byte[blob.length - SEALED_MAGIC.length - NONCE_LEN];
            System.arraycopy(blob, SEALED_MAGIC.length + NONCE_LEN, sealed, 0, sealed.length);
            String dirName = file.getParent() == null ? "" : file.getParent().getFileName().toString();
            byte[] aad = ("static:" + dirName).getBytes(java.nio.charset.StandardCharsets.US_ASCII);
            // seal() возвращает nonce||ct||tag, поэтому раскрываем через open (не openWithNonce).
            return com.wisp.crypto.XChaCha20Poly1305.open(staticKey, sealed, aad);
        } catch (Exception e) {
            return null;
        }
    }

    public static boolean startsWith(byte[] data, byte[] prefix) {
        if (data == null || data.length < prefix.length) return false;
        for (int i = 0; i < prefix.length; i++) {
            if (data[i] != prefix[i]) return false;
        }
        return true;
    }

    private static Path sidecarPath(Path file) {
        return file.resolveSibling(file.getFileName().toString() + ".chat");
    }

    /** Mime по расширению имени файла (для отдачи медиа). */
    public static String mimeForFileName(String name) {
        String lower = name == null ? "" : name.toLowerCase(Locale.ROOT);
        int dot = lower.lastIndexOf('.');
        String extension = dot >= 0 ? lower.substring(dot + 1) : "";
        return MEDIA_TYPES.getOrDefault(extension, "application/octet-stream");
    }

    public String url(String avatarPath, String remoteAvatarUrl) {
        if (avatarPath != null && !avatarPath.isEmpty()) {
            return publicBaseUrl + avatarPath;
        }
        if (remoteAvatarUrl == null || remoteAvatarUrl.isBlank()) {
            return null;
        }
        return remoteAvatarUrl;
    }

    public String publicUrl(String path) {
        if (path == null || path.isBlank()) return null;
        if (path.startsWith("http://") || path.startsWith("https://")) return path;
        return publicBaseUrl + path;
    }

    public void deleteVoice(String voicePath) {
        if (voicePath == null || !voicePath.startsWith(VOICE_PREFIX)) return;
        try {
            Path file = voiceDir.resolve(Paths.get(voicePath).getFileName().toString());
            Files.deleteIfExists(file);
            Files.deleteIfExists(sidecarPath(file));
        } catch (IOException ignored) {
        }
    }

    private static String voiceExtension(String name, String contentType) {
        if (name.endsWith(".webm") || contentType.contains("webm")) return ".webm";
        if (name.endsWith(".ogg") || contentType.contains("ogg")) return ".ogg";
        if (name.endsWith(".mp3") || contentType.contains("mpeg") || contentType.contains("mp3")) return ".mp3";
        if (name.endsWith(".wav") || contentType.contains("wav")) return ".wav";
        if (name.endsWith(".m4a") || contentType.contains("mp4") || contentType.contains("m4a") || name.endsWith(".mp4")) return ".m4a";
        return null;
    }

    public void delete(String avatarPath) {
        if (avatarPath == null || !avatarPath.startsWith(MEDIA_PREFIX)) {
            return;
        }
        try {
            Files.deleteIfExists(avatarsDir.resolve(Paths.get(avatarPath).getFileName().toString()));
        } catch (IOException ignored) {

        }
    }

    public void deleteBanner(String bannerPath) {
        if (bannerPath == null || !bannerPath.startsWith(BANNER_PREFIX)) {
            return;
        }
        try {
            Files.deleteIfExists(bannersDir.resolve(Paths.get(bannerPath).getFileName().toString()));
        } catch (IOException ignored) {

        }
    }

    private String inspectBanner(byte[] bytes, String originalName, String contentType) {
        String name = originalName == null ? "" : originalName.toLowerCase(Locale.ROOT);
        String type = contentType == null ? "" : contentType.toLowerCase(Locale.ROOT);
        if (name.endsWith(".mp4") || type.equals("video/mp4")) {
            if (!looksLikeVideo(bytes, ".mp4")) {
                throw unsupported();
            }
            return ".mp4";
        }
        if (name.endsWith(".webm") || type.equals("video/webm")) {
            if (!looksLikeVideo(bytes, ".webm")) {
                throw unsupported();
            }
            return ".webm";
        }
        return inspectImage(bytes);
    }

    private static boolean looksLikeVideo(byte[] bytes, String extension) {
        if (".mp4".equals(extension)) {
            return bytes.length >= 12
                    && bytes[4] == 'f' && bytes[5] == 't' && bytes[6] == 'y' && bytes[7] == 'p';
        }
        return bytes.length >= 4
                && (bytes[0] & 0xFF) == 0x1A
                && (bytes[1] & 0xFF) == 0x45
                && (bytes[2] & 0xFF) == 0xDF
                && (bytes[3] & 0xFF) == 0xA3;
    }

    private String inspectImage(byte[] bytes) {
        try (ImageInputStream input = ImageIO.createImageInputStream(new ByteArrayInputStream(bytes))) {
            if (input == null) {
                throw unsupported();
            }
            Iterator<ImageReader> readers = ImageIO.getImageReaders(input);
            if (!readers.hasNext()) {
                throw unsupported();
            }
            ImageReader reader = readers.next();
            try {
                reader.setInput(input, true, true);
                int width = reader.getWidth(0);
                int height = reader.getHeight(0);
                String format = reader.getFormatName().toLowerCase(Locale.ROOT);

                String extension = switch (format) {
                    case "jpeg", "jpg" -> ".jpg";
                    case "png" -> ".png";
                    case "gif" -> ".gif";
                    default -> null;
                };
                if (extension == null) {
                    throw unsupported();
                }
                if (width <= 0 || height <= 0 || width > 4096 || height > 4096) {
                    throw new ApiException(HttpStatus.UNSUPPORTED_MEDIA_TYPE, "UNSUPPORTED_MEDIA_TYPE",
                            "Изображение должно быть не больше 4096×4096");
                }
                return extension;
            } finally {
                reader.dispose();
            }
        } catch (IOException e) {
            throw unsupported();
        }
    }

    private static String safeExtension(String rawName) {
        String name = safeFileName(rawName);
        int dot = name.lastIndexOf('.');
        if (dot < 0 || dot == name.length() - 1) {
            return "";
        }
        String extension = name.substring(dot + 1).toLowerCase(Locale.ROOT);
        return extension.matches("[a-z0-9]{1,10}") ? extension : "";
    }

    private static String safeFileName(String rawName) {
        String name = rawName == null ? "" : rawName.replace('\\', '/');
        int slash = name.lastIndexOf('/');
        if (slash >= 0) {
            name = name.substring(slash + 1);
        }
        StringBuilder safe = new StringBuilder();
        for (int i = 0; i < name.length() && safe.length() < 200; i++) {
            char c = name.charAt(i);
            if (Character.isISOControl(c) || c == '"' || c == '\\' || c == '/' || c == ':') {
                continue;
            }
            safe.append(c);
        }
        return safe.toString();
    }

    private static Map<String, String> mediaTypes() {
        Map<String, String> types = new LinkedHashMap<>();
        types.put("jpg", "image/jpeg");
        types.put("jpeg", "image/jpeg");
        types.put("png", "image/png");
        types.put("gif", "image/gif");
        types.put("webp", "image/webp");
        types.put("mp4", "video/mp4");
        types.put("webm", "video/webm");
        types.put("mov", "video/quicktime");
        types.put("mp3", "audio/mpeg");
        types.put("ogg", "audio/ogg");
        types.put("wav", "audio/wav");
        types.put("m4a", "audio/mp4");
        types.put("pdf", "application/pdf");
        types.put("txt", "text/plain");
        types.put("csv", "text/csv");
        types.put("json", "application/json");
        types.put("zip", "application/zip");
        types.put("7z", "application/x-7z-compressed");
        types.put("rar", "application/x-rar-compressed");
        types.put("doc", "application/msword");
        types.put("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        types.put("xls", "application/vnd.ms-excel");
        types.put("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        types.put("ppt", "application/vnd.ms-powerpoint");
        types.put("pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
        types.put("apk", "application/vnd.android.package-archive");
        types.put("epub", "application/epub+zip");
        return Map.copyOf(types);
    }

    private ApiException unsupported() {
        return new ApiException(HttpStatus.UNSUPPORTED_MEDIA_TYPE, "UNSUPPORTED_MEDIA_TYPE",
                "Поддерживаются изображения JPEG, PNG или GIF");
    }
}
