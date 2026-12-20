package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.security.RequestContext;
import com.wisp.service.BotApiService;
import com.wisp.web.dto.ApiDtos;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;

import java.util.Map;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/bots")
public class BotCallbackController {

    private final BotApiService bots;

    public BotCallbackController(BotApiService bots) {
        this.bots = bots;
    }

    @PostMapping("/callback/{botUserId}")
    @ResponseStatus(HttpStatus.CREATED)
    public ApiDtos.MessageDto callback(@PathVariable String botUserId,
                                       @RequestBody(required = false) ApiDtos.BotCallbackRequest body,
                                       HttpServletRequest request) {
        if (body == null || body.messageId() == null || body.callbackData() == null) {
            throw new ValidationException(Map.of("callbackData", "messageId and callbackData are required"));
        }
        return bots.callback(RequestContext.userId(request), parseId(botUserId), parseId(body.messageId()),
                body.callbackData());
    }

    private static UUID parseId(String value) {
        try {
            return UUID.fromString(value);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор");
        }
    }
}
