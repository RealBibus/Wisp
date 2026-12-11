package com.wisp.web;

import com.wisp.media.MediaStore;
import org.springframework.http.CacheControl;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RestController;

import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Duration;
import java.util.UUID;

/**
 * Раздача зашифрованных блобов: медиа и голосовые расшифровываются ChatKey'ом чата
 * (конверт IGC1 + sidecar chatId), аватары и баннеры — ключом из MasterKey.
 * Перекрывает статический resource handler для /media/**. Поверх этого фильтр
 * IgnisCloudFilter дополнительно упаковывает ответ в ign2, если клиент прислал
 * заголовки Ignis Cloud (канал клиент↔сервер).
 */
@RestController
public class MediaContentController {

    private final MediaStore media;

    public MediaContentController(MediaStore media) {
        this.media = media;
    }

    @GetMapping("/media/media/**")
    public ResponseEntity<byte[]> chatMedia(jakarta.servlet.http.HttpServletRequest request) {
        return serve(request, "/media/media/", media.chatMediaDir(), false);
    }

    @GetMapping("/media/voice/**")
    public ResponseEntity<byte[]> voice(jakarta.servlet.http.HttpServletRequest request) {
        return serve(request, "/media/voice/", media.voiceDir(), false);
    }

    @GetMapping("/media/avatars/**")
    public ResponseEntity<byte[]> avatars(jakarta.servlet.http.HttpServletRequest request) {
        return serve(request, "/media/avatars/", media.avatarsDir(), true);
    }

    @GetMapping("/media/banners/**")
    public ResponseEntity<byte[]> banners(jakarta.servlet.http.HttpServletRequest request) {
        return serve(request, "/media/banners/", media.bannersDir(), true);
    }

    private ResponseEntity<byte[]> serve(jakarta.servlet.http.HttpServletRequest request,
                                         String prefix, Path baseDir, boolean staticKey) {
        String uri = request.getRequestURI();
        if (!uri.startsWith(prefix)) {
            return ResponseEntity.notFound().build();
        }
        String relative = uri.substring(prefix.length());
        if (relative.isBlank() || relative.contains("..") || relative.contains("\\")) {
            return ResponseEntity.notFound().build();
        }
        Path file = baseDir.resolve(relative).normalize();
        if (!file.startsWith(baseDir) || !Files.isRegularFile(file)) {
            return ResponseEntity.notFound().build();
        }
        byte[] bytes = staticKey ? media.readUnsealedStatic(file) : media.readUnsealed(file);
        if (bytes == null) {
            return ResponseEntity.status(HttpStatus.NOT_FOUND).build();
        }
        String name = file.getFileName().toString();
        MediaType type = MediaType.parseMediaType(MediaStore.mimeForFileName(name));
        return ResponseEntity.ok()
                .contentType(type)
                .cacheControl(CacheControl.maxAge(Duration.ofDays(30)).cachePublic().immutable())
                .eTag(etag(bytes))
                .body(bytes);
    }

    private static String etag(byte[] bytes) {
        return "\"" + UUID.nameUUIDFromBytes(bytes) + "\"";
    }
}
