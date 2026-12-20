package com.wisp.web;

import com.wisp.config.DeletePolicy;
import com.wisp.config.LiveLimits;
import com.wisp.web.dto.ApiDtos;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;


@RestController
@RequestMapping("/api/v1/client-config")
public class ClientConfigController {

    private final DeletePolicy deletePolicy;
    private final LiveLimits limits;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public ClientConfigController(DeletePolicy deletePolicy, LiveLimits limits,
                                  com.wisp.service.ServiceToggleService serviceToggles) {
        this.deletePolicy = deletePolicy;
        this.limits = limits;
        this.serviceToggles = serviceToggles;
    }

    @GetMapping
    public ApiDtos.ClientConfigDto get() {
        return new ApiDtos.ClientConfigDto(deletePolicy.isAllowDeleteOthers(), dto(limits.get()),
                serviceToggles.toggleMap());
    }

    public static ApiDtos.LimitsDto dto(LiveLimits.Limits limits) {
        return new ApiDtos.LimitsDto(
                limits.maxTextLength(),
                limits.maxVoiceSeconds(),
                limits.maxCallMinutes(),
                limits.maxFileBytes());
    }
}
