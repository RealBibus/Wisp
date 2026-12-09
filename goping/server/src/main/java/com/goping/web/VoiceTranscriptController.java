package com.goping.web;

import com.goping.error.ApiException;
import com.goping.error.ValidationException;
import com.goping.realtime.RealtimeEvents;
import com.goping.repository.ChatRepository;
import com.goping.repository.MessageRepository;
import com.goping.repository.VoiceTranscriptRepository;
import com.goping.security.RequestContext;
import com.goping.service.VoiceTranscriptionService;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

import java.time.Instant;
import java.util.Map;
import java.util.UUID;

/**
 * Расшифровка голосовых сообщений. Аудио декодирует клиент и присылает WAV
 * 16 кГц моно; на сервере живёт офлайн-движок Vosk (русский + английский,
 * язык определяется автоматически — см. VoiceTranscriptionService).
 */
@RestController
@RequestMapping("/api/v1/messages/{messageId}/transcript")
public class VoiceTranscriptController {

    private final MessageRepository messages;
    private final ChatRepository chats;
    private final VoiceTranscriptRepository transcripts;
    private final VoiceTranscriptionService engine;
    private final RealtimeEvents realtime;

    public VoiceTranscriptController(MessageRepository messages,
                                     ChatRepository chats,
                                     VoiceTranscriptRepository transcripts,
                                     VoiceTranscriptionService engine,
                                     RealtimeEvents realtime) {
        this.messages = messages;
        this.chats = chats;
        this.transcripts = transcripts;
        this.engine = engine;
        this.realtime = realtime;
    }

    /** Сохранённая расшифровка — отдаём сразу. */
    @GetMapping
    public Map<String, Object> get(@PathVariable String messageId, HttpServletRequest request) {
        UUID id = requireAccessibleMessage(messageId, request);
        return transcripts.findTranscript(id.toString())
                .<Map<String, Object>>map(row -> Map.of(
                        "text", row.text(),
                        "source", row.source()))
                .orElseGet(() -> Map.of("text", "", "source", "none"));
    }

    /** Расшифровка сырым движком распознавания (Vosk ru+en): клиент присылает WAV 16 кГц моно. */
    @PostMapping(value = "/recognize", consumes = org.springframework.http.MediaType.MULTIPART_FORM_DATA_VALUE)
    public Map<String, Object> recognize(@PathVariable String messageId,
                                         @RequestParam("audio") org.springframework.web.multipart.MultipartFile audio,
                                         HttpServletRequest request) throws java.io.IOException {
        UUID id = requireAccessibleMessage(messageId, request);

        // Уже расшифровано — не распознаём заново.
        var stored = transcripts.findTranscript(id.toString());
        if (stored.isPresent() && !stored.get().text().isBlank()) {
            return Map.of("text", stored.get().text(), "confidence", 1.0, "source", stored.get().source());
        }

        if (!engine.isSpeechEngineAvailable()) {
            return Map.of("text", "", "confidence", 0.0, "source", "none", "engine", false);
        }

        byte[] wav = audio.getBytes();
        if (wav.length == 0) {
            throw new ValidationException(Map.of("audio", "Пустое аудио"));
        }
        VoiceTranscriptionService.Recognition recognition = engine.recognizeSpeech(wav);
        String text = recognition.text();
        if (!text.isBlank()) {
            transcripts.saveTranscript(id.toString(), text, "auto", Instant.now().toEpochMilli());
            realtime.messageTranscript(chatIdOf(id), id, text);
        }
        return Map.of("text", text,
                "confidence", recognition.confidence(),
                "language", recognition.language(),
                "source", text.isBlank() ? "none" : "engine");
    }

    // ---------- служебное ----------

    private UUID requireAccessibleMessage(String messageId, HttpServletRequest request) {
        UUID id;
        try {
            id = UUID.fromString(messageId);
        } catch (IllegalArgumentException e) {
            throw new ValidationException(Map.of("messageId", "некорректный идентификатор"));
        }
        UUID chatId = chatIdOf(id);
        if (!chats.isMember(chatId, RequestContext.userId(request))) {
            throw ApiException.notFound();
        }
        return id;
    }

    private UUID chatIdOf(UUID messageId) {
        return messages.findById(messageId)
                .map(MessageRepository.EncryptedMessage::chatId)
                .orElseThrow(ApiException::notFound);
    }
}
