package com.wisp.service;

import com.fasterxml.jackson.databind.ObjectMapper;
import com.wisp.web.dto.ApiDtos;

import java.util.List;
import java.util.Optional;

/** Serializes bot messages without changing the regular text-message contract. */
public final class BotMessagePayloadCodec {

    /** Displayed when a bot callback payload cannot be decoded or has no known button label. */
    public static final String GENERIC_CALLBACK_TEXT = "Button pressed";
    /** Displayed when a bot message payload cannot be decoded. */
    public static final String GENERIC_BOT_TEXT = "Bot message";

    private static final ObjectMapper JSON = new ObjectMapper();

    private BotMessagePayloadCodec() {
    }

    public static String encode(String text, List<ApiDtos.BotButtonDto> buttons) {
        try {
            return JSON.writeValueAsString(new ApiDtos.BotMessagePayload(text, buttons));
        } catch (Exception e) {
            throw new IllegalStateException("Unable to encode bot message", e);
        }
    }

    public static String encodeCallback(String messageId, String callbackData, String label) {
        try {
            return JSON.writeValueAsString(new ApiDtos.BotCallbackPayload(messageId, callbackData, label));
        } catch (Exception e) {
            throw new IllegalStateException("Unable to encode bot callback", e);
        }
    }

    public static String encodeCallback(String messageId, String callbackData) {
        return encodeCallback(messageId, callbackData, null);
    }

    public static ApiDtos.BotCallbackPayload decodeCallback(String payload) {
        try {
            return JSON.readValue(payload, ApiDtos.BotCallbackPayload.class);
        } catch (Exception ignored) {
            return new ApiDtos.BotCallbackPayload("", "", null);
        }
    }

    /** Human-readable text for a stored bot_callback payload; never raw callback data or JSON. */
    public static String callbackLabel(ApiDtos.BotCallbackPayload callback) {
        if (callback == null || callback.label() == null || callback.label().isBlank()) {
            return GENERIC_CALLBACK_TEXT;
        }
        return callback.label();
    }

    public static ApiDtos.BotMessagePayload decode(String payload) {
        if (payload == null || payload.isBlank()) {
            return new ApiDtos.BotMessagePayload("", List.of());
        }
        try {
            ApiDtos.BotMessagePayload decoded = JSON.readValue(payload, ApiDtos.BotMessagePayload.class);
            return new ApiDtos.BotMessagePayload(
                    decoded.text() == null ? "" : decoded.text(),
                    decoded.buttons() == null ? List.of() : List.copyOf(decoded.buttons()));
        } catch (Exception ignored) {
            // A malformed legacy payload is still displayed as text, never hidden.
            return new ApiDtos.BotMessagePayload(payload, List.of());
        }
    }

    /**
     * Decodes a bot message payload strictly: empty when the payload is missing or is not
     * a valid bot payload. Used for previews/replies where raw JSON must never be shown.
     */
    public static Optional<ApiDtos.BotMessagePayload> tryDecode(String payload) {
        if (payload == null || payload.isBlank()) {
            return Optional.empty();
        }
        try {
            ApiDtos.BotMessagePayload decoded = JSON.readValue(payload, ApiDtos.BotMessagePayload.class);
            if (decoded.text() == null && (decoded.buttons() == null || decoded.buttons().isEmpty())) {
                return Optional.empty();
            }
            return Optional.of(new ApiDtos.BotMessagePayload(
                    decoded.text() == null ? "" : decoded.text(),
                    decoded.buttons() == null ? List.of() : List.copyOf(decoded.buttons())));
        } catch (Exception ignored) {
            return Optional.empty();
        }
    }

    /** Human-readable text for a stored bot message payload; never raw JSON. */
    public static String botText(ApiDtos.BotMessagePayload payload) {
        if (payload == null || payload.text() == null || payload.text().isBlank()) {
            return GENERIC_BOT_TEXT;
        }
        return payload.text();
    }
}
