package com.wisp.web;

import com.wisp.domain.User;
import com.wisp.domain.UserBot;
import com.wisp.error.ApiException;
import com.wisp.security.RequestContext;
import com.wisp.service.UserBotService;
import com.wisp.web.dto.ApiDtos;
import com.wisp.web.dto.BotDto;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PatchMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;

import java.util.List;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/bots")
public class BotController {

    private final UserBotService bots;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public BotController(UserBotService bots, com.wisp.service.ServiceToggleService serviceToggles) {
        this.bots = bots;
        this.serviceToggles = serviceToggles;
    }

    @PostMapping
    @ResponseStatus(HttpStatus.CREATED)
    public ApiDtos.BotCreatedResponse create(@RequestBody(required = false) ApiDtos.CreateBotRequest body,
                                             HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.CREATE_BOTS);
        UserBotService.CreatedBot created = bots.create(
                RequestContext.userId(request),
                body == null ? null : body.name(),
                body == null ? null : body.description(),
                body == null ? null : body.greeting(),
                body == null ? null : body.capabilities());
        return new ApiDtos.BotCreatedResponse(dto(created.bot()), created.apiKey());
    }
    @GetMapping
    public ApiDtos.BotListResponse list(HttpServletRequest request) {
        List<BotDto> items = bots.list(RequestContext.userId(request)).stream()
                .map(this::dto)
                .toList();
        return new ApiDtos.BotListResponse(items);
    }

    @PatchMapping("/{id}")
    public BotDto update(@PathVariable String id, @RequestBody(required = false) ApiDtos.UpdateBotRequest body,
                         HttpServletRequest request) {
        UserBot updated = bots.update(RequestContext.userId(request), parseId(id),
                body == null ? null : body.name(),
                body == null ? null : body.description(),
                body == null ? null : body.greeting(),
                body == null ? null : body.capabilities());
        return dto(updated);
    }

    @DeleteMapping("/{id}")
    @ResponseStatus(HttpStatus.NO_CONTENT)
    public void delete(@PathVariable String id, HttpServletRequest request) {
        bots.delete(RequestContext.userId(request), parseId(id));
    }

    private BotDto dto(UserBot bot) {
        User botUser = bots.botUser(bot).orElse(null);
        return new BotDto(bot.id().toString(), bot.name(), bot.description(), bot.createdAt(),
                bot.botUserId().toString(), botUser == null ? null : botUser.username(),
                bot.greeting(), bot.capabilities());
    }

    private static UUID parseId(String value) {
        try {
            return UUID.fromString(value);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор бота");
        }
    }
}
