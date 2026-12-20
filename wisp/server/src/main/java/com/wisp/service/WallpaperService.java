package com.wisp.service;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.wisp.domain.User;
import com.wisp.domain.Wallpaper;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.repository.UserRepository;
import com.wisp.repository.WallpaperRepository;
import com.wisp.web.dto.WallpaperDto;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.time.Instant;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.UUID;

@Service
public class WallpaperService {

    private static final int MAX_TITLE = 100;
    private static final int MAX_SETTINGS = 8_000;
    private static final int MAX_IMAGE_DATA = 8_000_000;
    private static final ObjectMapper JSON = new ObjectMapper();

    private final WallpaperRepository wallpapers;
    private final UserRepository users;

    public WallpaperService(WallpaperRepository wallpapers, UserRepository users) {
        this.wallpapers = wallpapers;
        this.users = users;
    }

    public List<WallpaperDto> list() {
        List<WallpaperDto> result = new ArrayList<>();
        for (Wallpaper wallpaper : wallpapers.findAll()) {
            result.add(toDto(wallpaper));
        }
        return List.copyOf(result);
    }

    @Transactional
    public WallpaperDto publish(UUID ownerId, WallpaperDto.CreateRequest body) {
        if (body == null) throw new ValidationException(Map.of("body", "укажите обои"));
        String title = validateTitle(body.title());
        String settings = validateSettings(body.settingsJson());
        String image = validateImage(body.thumbnailData());
        Wallpaper wallpaper = new Wallpaper(UUID.randomUUID(), ownerId, title, settings, image,
                Instant.now(), 0);
        wallpapers.create(wallpaper);
        return toDto(wallpaper);
    }

    @Transactional
    public WallpaperDto.DownloadResponse download(UUID id) {
        Wallpaper wallpaper = wallpapers.findById(id).orElseThrow(ApiException::notFound);
        wallpapers.incrementDownloads(id);
        String extension = wallpaper.thumbnailData().startsWith("data:image/jpeg;") ? ".jpg" : ".png";
        return new WallpaperDto.DownloadResponse(safeFileName(wallpaper.title()) + extension,
                wallpaper.thumbnailData());
    }

    @Transactional
    public void delete(UUID ownerId, UUID id) {
        if (!wallpapers.deleteByIdAndOwnerId(id, ownerId)) throw ApiException.notFound();
    }

    private WallpaperDto toDto(Wallpaper wallpaper) {
        User author = users.findById(wallpaper.ownerId()).orElse(null);
        return new WallpaperDto(
                wallpaper.id().toString(),
                wallpaper.title(),
                author == null ? "Wisp User" : author.nickname(),
                author == null ? "" : author.username(),
                wallpaper.thumbnailData(),
                wallpaper.settingsJson(),
                wallpaper.createdAt(),
                wallpaper.downloads()
        );
    }

    private static String validateTitle(String raw) {
        if (raw == null || raw.isBlank()) throw new ValidationException(Map.of("title", "укажите название"));
        String title = raw.strip();
        if (title.codePointCount(0, title.length()) > MAX_TITLE || title.codePoints().anyMatch(Character::isISOControl)) {
            throw new ValidationException(Map.of("title", "некорректное название"));
        }
        return title;
    }

    private static String validateSettings(String raw) {
        String settings = raw == null || raw.isBlank() ? "{}" : raw.strip();
        if (settings.length() > MAX_SETTINGS) throw new ValidationException(Map.of("settings", "настройки слишком большие"));
        try {
            JsonNode node = JSON.readTree(settings);
            if (node == null || !node.isObject()) throw new IllegalArgumentException();
            return settings;
        } catch (Exception e) {
            throw new ValidationException(Map.of("settings", "настройки должны быть JSON-объектом"));
        }
    }

    private static String validateImage(String raw) {
        if (raw == null || raw.isBlank()) throw new ValidationException(Map.of("thumbnailData", "Добавьте изображение"));
        if (raw.length() > MAX_IMAGE_DATA) throw new ValidationException(Map.of("thumbnailData", "Изображение слишком большое"));
        boolean png = raw.startsWith("data:image/png;base64,");
        boolean jpeg = raw.startsWith("data:image/jpeg;base64,");
        if (!png && !jpeg) throw new ValidationException(Map.of("thumbnailData", "Нужен PNG или JPEG data URL"));
        String encoded = raw.substring(raw.indexOf(',') + 1);
        try {
            byte[] bytes = Base64.getDecoder().decode(encoded);
            if (bytes.length == 0 || bytes.length > 6_000_000) throw new IllegalArgumentException();
        } catch (IllegalArgumentException e) {
            throw new ValidationException(Map.of("thumbnailData", "Некорректное изображение"));
        }
        return raw;
    }

    private static String safeFileName(String title) {
        String value = title.replaceAll("[^a-zA-Z0-9а-яА-ЯёЁ_-]+", "-").replaceAll("^-+|-+$", "");
        return (value.isBlank() ? "wallgen-wallpaper" : value) + "-" + UUID.randomUUID().toString().substring(0, 8);
    }
}
