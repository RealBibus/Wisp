package com.wisp.web;

import com.wisp.domain.User;
import com.wisp.security.RequestContext;
import com.wisp.service.UserService;
import com.wisp.web.dto.ApiDtos;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.web.bind.annotation.PatchMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

@RestController
@RequestMapping("/api/v1/profile")
public class ProfileController {

    private final UserService users;
    private final DtoMapper mapper;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public ProfileController(UserService users, DtoMapper mapper,
                             com.wisp.service.ServiceToggleService serviceToggles) {
        this.users = users;
        this.mapper = mapper;
        this.serviceToggles = serviceToggles;
    }

    @PatchMapping
    public ApiDtos.UserEnvelope patch(@RequestBody ApiDtos.UpdateProfileSettingsRequest body,
                                      HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.updateProfile(RequestContext.userId(request), new UserService.UpdateProfileInput(
                null, null, null, body.birthDateSet(), body.birthDate(),
                body.showBirthDateSet(), body.showBirthDate()));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }
}
