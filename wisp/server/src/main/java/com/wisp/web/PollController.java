package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.realtime.RealtimeEvents;
import com.wisp.security.RequestContext;
import com.wisp.service.PollService;
import com.wisp.web.dto.ApiDtos;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

import java.util.UUID;


@RestController
@RequestMapping("/api/v1/chats/{chatId}/polls")
public class PollController {

    private final PollService polls;
    private final RealtimeEvents realtime;
    private final DtoMapper mapper;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public PollController(PollService polls, RealtimeEvents realtime, DtoMapper mapper,
                          com.wisp.service.ServiceToggleService serviceToggles) {
        this.polls = polls;
        this.realtime = realtime;
        this.mapper = mapper;
        this.serviceToggles = serviceToggles;
    }

    @PostMapping
    public ResponseEntity<ApiDtos.PollDto> create(
            @PathVariable String chatId,
            @RequestBody(required = false) ApiDtos.CreatePollRequest body,
            HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.SEND_MESSAGES);
        UUID chat = parseChatId(chatId);
        String question = body == null ? null : body.question();
        PollService.CreatedPoll created = polls.create(
                RequestContext.userId(request), chat, question, body == null ? null : body.options());
        realtime.messageCreated(chat, mapper.message(created.message()));
        realtime.pollUpdated(chat, created.poll());
        return ResponseEntity.status(HttpStatus.CREATED).body(created.poll());
    }

    @GetMapping("/{pollId}")
    public ApiDtos.PollDto get(
            @PathVariable String chatId,
            @PathVariable String pollId,
            HttpServletRequest request) {
        return polls.get(RequestContext.userId(request), parseChatId(chatId), pollId);
    }

    @PostMapping("/{pollId}/vote")
    public ApiDtos.PollDto vote(
            @PathVariable String chatId,
            @PathVariable String pollId,
            @RequestBody(required = false) ApiDtos.VotePollRequest body,
            HttpServletRequest request) {
        String optionId = body == null ? null : body.optionId();
        ApiDtos.PollDto poll = polls.vote(
                RequestContext.userId(request), parseChatId(chatId), pollId, optionId);
        realtime.pollUpdated(parseChatId(chatId), poll);
        return poll;
    }

    @PostMapping("/{pollId}/close")
    public ApiDtos.PollDto close(
            @PathVariable String chatId,
            @PathVariable String pollId,
            HttpServletRequest request) {
        ApiDtos.PollDto poll = polls.close(RequestContext.userId(request), parseChatId(chatId), pollId);
        realtime.pollUpdated(parseChatId(chatId), poll);
        return poll;
    }

    @DeleteMapping("/{pollId}/vote")
    public ApiDtos.PollDto withdrawVote(
            @PathVariable String chatId,
            @PathVariable String pollId,
            HttpServletRequest request) {
        ApiDtos.PollDto poll = polls.withdrawVote(RequestContext.userId(request), parseChatId(chatId), pollId);
        realtime.pollUpdated(parseChatId(chatId), poll);
        return poll;
    }

    private static UUID parseChatId(String raw) {
        try {
            return UUID.fromString(raw);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор чата");
        }
    }
}
