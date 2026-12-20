package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.service.BotApiService;
import com.wisp.web.dto.ApiDtos;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestHeader;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;

import java.util.Map;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/bot-api")
public class BotApiController {

    private final BotApiService bots;

    public BotApiController(BotApiService bots) {
        this.bots = bots;
    }

    @PostMapping("/{botId}/send")
    @ResponseStatus(HttpStatus.CREATED)
    public ApiDtos.MessageDto send(@PathVariable String botId,
                                   @RequestHeader(value = "X-Bot-Api-Key", required = false) String apiKey,
                                   @RequestBody(required = false) ApiDtos.BotSendRequest body) {
        if (body == null || body.userId() == null || body.userId().isBlank()) {
            throw new ValidationException(Map.of("userId", "укажите пользователя"));
        }
        return bots.send(parseId(botId), apiKey, parseId(body.userId()), body.text(), body.buttons());
    }

    @GetMapping("/{botId}/messages")
    public ApiDtos.MessageListResponse messages(@PathVariable String botId,
                                                @RequestHeader(value = "X-Bot-Api-Key", required = false) String apiKey,
                                                @RequestParam(defaultValue = "50") int limit) {
        return new ApiDtos.MessageListResponse(bots.messages(parseId(botId), apiKey, limit), null);
    }

    private static UUID parseId(String value) {
        try {
            return UUID.fromString(value);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор");
        }
    }
}
