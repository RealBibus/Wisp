package com.goping.repository;

import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Repository;

import java.util.List;
import java.util.Optional;

/** Сохранённые расшифровки голосовых сообщений. */
@Repository
public class VoiceTranscriptRepository {

    public record TranscriptRow(String messageId, String text, String source, long updatedAt) {
    }

    private final JdbcTemplate jdbc;

    public VoiceTranscriptRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public Optional<TranscriptRow> findTranscript(String messageId) {
        List<TranscriptRow> rows = jdbc.query("""
                        SELECT message_id, text, source, updated_at
                        FROM voice_transcripts
                        WHERE message_id = ?
                        """,
                (rs, i) -> new TranscriptRow(
                        rs.getString("message_id"),
                        rs.getString("text"),
                        rs.getString("source"),
                        rs.getLong("updated_at")),
                messageId);
        return rows.stream().findFirst();
    }

    public void saveTranscript(String messageId, String text, String source, long updatedAt) {
        jdbc.update("""
                        INSERT INTO voice_transcripts (message_id, text, source, updated_at)
                        VALUES (?, ?, ?, ?)
                        ON CONFLICT(message_id) DO UPDATE SET
                            text = excluded.text,
                            source = excluded.source,
                            updated_at = excluded.updated_at
                        """,
                messageId, text, source, updatedAt);
    }
}
