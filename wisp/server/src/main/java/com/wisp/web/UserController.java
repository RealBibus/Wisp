package com.wisp.web;

import com.wisp.domain.User;
import com.wisp.error.ApiException;
import com.wisp.error.ValidationException;
import com.wisp.security.RequestContext;
import com.wisp.service.UserService;
import com.wisp.web.dto.ApiDtos;
import com.wisp.web.dto.UserDto;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PatchMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RequestPart;
import org.springframework.web.bind.annotation.RestController;
import org.springframework.web.multipart.MultipartFile;

import java.util.List;
import java.util.Map;
import java.util.UUID;

@RestController
@RequestMapping("/api/v1/users")
public class UserController {

    private final UserService users;
    private final DtoMapper mapper;
    private final com.wisp.web.filter.IgnisCloudParts ignisParts;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public UserController(UserService users, DtoMapper mapper,
                          com.wisp.web.filter.IgnisCloudParts ignisParts,
                          com.wisp.service.ServiceToggleService serviceToggles) {
        this.users = users;
        this.mapper = mapper;
        this.ignisParts = ignisParts;
        this.serviceToggles = serviceToggles;
    }

    @GetMapping("/me")
    public ApiDtos.UserEnvelope me(HttpServletRequest request) {
        User user = users.get(RequestContext.userId(request));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }





    @PatchMapping("/me")
    public ApiDtos.UserEnvelope updateMe(@RequestBody ApiDtos.UpdateProfileRequest body,
                                         HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.updateProfile(
                RequestContext.userId(request),
                new UserService.UpdateProfileInput(body.nickname(), body.username(), body.bio(),
                        body.birthDateSet(), body.birthDate(), body.showBirthDateSet(), body.showBirthDate())
        );
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }


    @GetMapping("/search")
    public ApiDtos.UserSearchResponse search(@RequestParam(required = false) String q,
                                             HttpServletRequest request) {
        UUID viewerId = RequestContext.userId(request);
        List<UserDto> found = users.search(viewerId, q).stream()
                .map(target -> mapper.user(target, viewerId))
                .toList();
        return new ApiDtos.UserSearchResponse(found);
    }


    @GetMapping("/username-available")
    public ApiDtos.UsernameAvailabilityResponse usernameAvailable(
            @RequestParam(required = false) String username) {
        if (username == null || username.isBlank()) {
            throw new ValidationException(Map.of("username", "укажите имя пользователя"));
        }
        UserService.UsernameStatus status = users.checkUsername(username);
        return new ApiDtos.UsernameAvailabilityResponse(
                status.username(),
                status.available(),
                status.reason()
        );
    }

    @PostMapping(value = "/me/avatar", consumes = MediaType.MULTIPART_FORM_DATA_VALUE)
    public ApiDtos.UserEnvelope uploadAvatar(@RequestPart("avatar") MultipartFile avatar,
                                             HttpServletRequest request) throws java.io.IOException {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.setAvatar(RequestContext.userId(request), ignisParts.wrap(request, avatar));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }

    @DeleteMapping("/me/avatar")
    public ApiDtos.UserEnvelope deleteAvatar(HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.deleteAvatar(RequestContext.userId(request));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }

    @PostMapping(value = "/me/banner", consumes = MediaType.MULTIPART_FORM_DATA_VALUE)
    public ApiDtos.UserEnvelope uploadBanner(@RequestPart("banner") MultipartFile banner,
                                             HttpServletRequest request) throws java.io.IOException {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.setBanner(RequestContext.userId(request), ignisParts.wrap(request, banner));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }

    @DeleteMapping("/me/banner")
    public ApiDtos.UserEnvelope deleteBanner(HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.EDIT_PROFILE);
        User user = users.deleteBanner(RequestContext.userId(request));
        return new ApiDtos.UserEnvelope(mapper.user(user));
    }


    @GetMapping("/{id}")
    public ApiDtos.UserEnvelope getById(@PathVariable String id, HttpServletRequest request) {
        UUID targetId;
        try {
            targetId = UUID.fromString(id);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID",
                    "Некорректный идентификатор пользователя");
        }

        User user = users.get(targetId);
        return new ApiDtos.UserEnvelope(mapper.user(user, RequestContext.userId(request)));
    }


    @GetMapping("/username/{username}")
    public ApiDtos.UserEnvelope getByUsername(@PathVariable String username,
                                              HttpServletRequest request) {
        User user = users.getByUsername(username);
        return new ApiDtos.UserEnvelope(mapper.user(user, RequestContext.userId(request)));
    }
}
