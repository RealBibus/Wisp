package com.wisp.repository;

import com.wisp.domain.Wallpaper;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.stereotype.Repository;

import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

@Repository
public class WallpaperRepository {

    private static final String COLUMNS =
            "id, owner_id, title, settings_json, thumbnail_data, created_at, downloads";

    private static final RowMapper<Wallpaper> MAPPER = (rs, rowNum) -> new Wallpaper(
            UUID.fromString(rs.getString("id")),
            UUID.fromString(rs.getString("owner_id")),
            rs.getString("title"),
            rs.getString("settings_json"),
            rs.getString("thumbnail_data"),
            Instant.ofEpochMilli(rs.getLong("created_at")),
            rs.getInt("downloads")
    );

    private final JdbcTemplate jdbc;

    public WallpaperRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public List<Wallpaper> findAll() {
        return jdbc.query("SELECT " + COLUMNS + " FROM wallpapers ORDER BY created_at DESC LIMIT 100", MAPPER);
    }

    public Optional<Wallpaper> findById(UUID id) {
        List<Wallpaper> found = jdbc.query("SELECT " + COLUMNS + " FROM wallpapers WHERE id = ?", MAPPER, id.toString());
        return found.stream().findFirst();
    }

    public void create(Wallpaper wallpaper) {
        jdbc.update("""
                        INSERT INTO wallpapers
                            (id, owner_id, title, settings_json, thumbnail_data, created_at, downloads)
                        VALUES (?, ?, ?, ?, ?, ?, 0)
                        """,
                wallpaper.id().toString(),
                wallpaper.ownerId().toString(),
                wallpaper.title(),
                wallpaper.settingsJson(),
                wallpaper.thumbnailData(),
                wallpaper.createdAt().toEpochMilli());
    }

    public void incrementDownloads(UUID id) {
        jdbc.update("UPDATE wallpapers SET downloads = downloads + 1 WHERE id = ?", id.toString());
    }

    public boolean deleteByIdAndOwnerId(UUID id, UUID ownerId) {
        return jdbc.update("DELETE FROM wallpapers WHERE id = ? AND owner_id = ?",
                id.toString(), ownerId.toString()) == 1;
    }
}
