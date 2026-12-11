package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.repository.ChatRepository;
import com.wisp.repository.MessageRepository;
import com.wisp.repository.VoiceTranscriptRepository;
import com.wisp.security.RequestContext;
import com.wisp.service.VoiceTranscriptionService;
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






@RestController
@RequestMapping("/api/v1/messages/{messageId}/transcript")
public class VoiceTranscriptController {

    private final MessageRepository messages;
    private final ChatRepository chats;
    private final VoiceTranscriptRepository transcripts;
    private final VoiceTranscriptionService engine;
    private final RealtimeEvents realtime;
    private final com.wisp.web.filter.IgnisCloudParts ignisParts;

    public VoiceTranscriptController(MessageRepository messages,
                                     ChatRepository chats,
                                     VoiceTranscriptRepository transcripts,
                                     VoiceTranscriptionService engine,
                                     RealtimeEvents realtime,
                                     com.wisp.web.filter.IgnisCloudParts ignisParts) {
        this.messages = messages;
        this.chats = chats;
        this.transcripts = transcripts;
        this.engine = engine;
        this.realtime = realtime;
        this.ignisParts = ignisParts;
    }


    @GetMapping
    public Map<String, Object> get(@PathVariable String messageId, HttpServletRequest request) {
        UUID id = requireAccessibleMessage(messageId, request);
        return transcripts.findTranscript(id.toString())
                .<Map<String, Object>>map(row -> Map.of(
                        "text", row.text(),
                        "source", row.source()))
                .orElseGet(() -> Map.of("text", "", "source", "none"));
    }


    @PostMapping(value = "/recognize", consumes = org.springframework.http.MediaType.MULTIPART_FORM_DATA_VALUE)
    public Map<String, Object> recognize(@PathVariable String messageId,
                                         @RequestParam("audio") org.springframework.web.multipart.MultipartFile audio,
                                         HttpServletRequest request) throws java.io.IOException {
        UUID id = requireAccessibleMessage(messageId, request);


        var stored = transcripts.findTranscript(id.toString());
        if (stored.isPresent() && !stored.get().text().isBlank()) {
            return Map.of("text", stored.get().text(), "confidence", 1.0, "source", stored.get().source());
        }

        if (!engine.isSpeechEngineAvailable()) {
            return Map.of("text", "", "confidence", 0.0, "source", "none", "engine", false);
        }

        byte[] wav = ignisParts.read(request, audio);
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
