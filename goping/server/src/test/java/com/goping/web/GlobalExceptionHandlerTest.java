package com.goping.web;

import com.goping.web.dto.ErrorDtos;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.web.multipart.support.MissingServletRequestPartException;

import java.util.Map;

import static org.assertj.core.api.Assertions.assertThat;

class GlobalExceptionHandlerTest {

    private final GlobalExceptionHandler handler = new GlobalExceptionHandler();

    @Test
    void oversizedUploadCodesFollowTheEndpoint() {
        assertThat(errorCode(uploadTooLarge("/api/v1/users/me/avatar")))
                .isEqualTo("AVATAR_TOO_LARGE");
        assertThat(errorCode(uploadTooLarge("/api/v1/chats/1/messages/voice")))
                .isEqualTo("VOICE_TOO_LARGE");
        assertThat(errorCode(uploadTooLarge("/api/v1/chats/1/messages/media")))
                .isEqualTo("FILE_TOO_LARGE");
    }

    @Test
    void missingPartNamesTheActualField() {
        assertThat(errorCode(missingPart("/api/v1/chats/1/messages/voice", "audio")))
                .isEqualTo("VALIDATION_ERROR");
        ErrorDtos.ErrorEnvelope body = missingPart("/api/v1/chats/1/messages/voice", "audio").getBody();
        assertThat(details(body)).containsEntry("audio", "файл обязателен");
        assertThat(body.error().message()).contains("audio");

        body = missingPart("/api/v1/users/me/avatar", "avatar").getBody();
        assertThat(details(body)).containsEntry("avatar", "файл обязателен");
    }

    private String errorCode(ResponseEntity<ErrorDtos.ErrorEnvelope> response) {
        assertThat(response.getStatusCode()).isNotEqualTo(HttpStatus.INTERNAL_SERVER_ERROR);
        return response.getBody().error().code();
    }

    private ResponseEntity<ErrorDtos.ErrorEnvelope> uploadTooLarge(String path) {
        return handler.handleMaxUpload(request(path));
    }

    private ResponseEntity<ErrorDtos.ErrorEnvelope> missingPart(String path, String part) {
        return handler.handleMissingPart(new MissingServletRequestPartException(part), request(path));
    }

    @SuppressWarnings("unchecked")
    private static Map<String, Object> details(ErrorDtos.ErrorEnvelope body) {
        return (Map<String, Object>) body.error().details();
    }

    private MockHttpServletRequest request(String path) {
        MockHttpServletRequest request = new MockHttpServletRequest("POST", path);
        request.setRemoteAddr("10.1.2.3");
        return request;
    }
}
