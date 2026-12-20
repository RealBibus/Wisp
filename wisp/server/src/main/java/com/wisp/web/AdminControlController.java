package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.repository.UserRepository;
import com.wisp.security.AdminSecret;
import com.wisp.service.ServiceToggleService;
import com.wisp.web.dto.ApiDtos;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestHeader;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

import java.util.UUID;

/**
 * Global service toggles and user admin-role management.
 * Protected by the same admin secret as the other /api/v1/admin/* endpoints.
 */
@RestController
@RequestMapping("/api/v1/admin")
public class AdminControlController {

    private final ServiceToggleService services;
    private final UserRepository users;
    private final AdminSecret adminSecret;

    public AdminControlController(ServiceToggleService services, UserRepository users,
                                  AdminSecret adminSecret) {
        this.services = services;
        this.users = users;
        this.adminSecret = adminSecret;
    }

    @GetMapping("/services")
    public ApiDtos.ServiceToggleListResponse listServices(
            @RequestHeader(value = "X-Admin-Secret", required = false) String secret) {
        adminSecret.require(secret);
        return new ApiDtos.ServiceToggleListResponse(services.all().stream()
                .map(t -> new ApiDtos.ServiceToggleDto(t.service(), t.enabled()))
                .toList());
    }

    @PutMapping("/services/{service}")
    public ApiDtos.ServiceToggleDto updateService(
            @PathVariable String service,
            @RequestBody(required = false) ApiDtos.UpdateServiceToggleRequest body,
            @RequestHeader(value = "X-Admin-Secret", required = false) String secret) {
        adminSecret.require(secret);
        if (body == null || body.enabled() == null) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR", "enabled обязателен");
        }
        services.setEnabled(service, body.enabled());
        return new ApiDtos.ServiceToggleDto(service, body.enabled());
    }

    @GetMapping("/users/{id}/admin")
    public ApiDtos.AdminUserDto getAdminRole(
            @PathVariable String id,
            @RequestHeader(value = "X-Admin-Secret", required = false) String secret) {
        adminSecret.require(secret);
        return dto(adminView(id));
    }

    @PutMapping("/users/{id}/admin")
    public ApiDtos.AdminUserDto setAdminRole(
            @PathVariable String id,
            @RequestBody(required = false) ApiDtos.UpdateAdminRoleRequest body,
            @RequestHeader(value = "X-Admin-Secret", required = false) String secret) {
        adminSecret.require(secret);
        if (body == null || body.admin() == null) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "VALIDATION_ERROR", "admin обязателен");
        }
        UUID userId = parseId(id);
        if (users.findAdminView(userId).isEmpty()) {
            throw ApiException.notFound();
        }
        users.setAdmin(userId, body.admin());
        return dto(users.findAdminView(userId).orElseThrow(ApiException::notFound));
    }

    private UserRepository.AdminUserView adminView(String id) {
        return users.findAdminView(parseId(id)).orElseThrow(ApiException::notFound);
    }

    private static ApiDtos.AdminUserDto dto(UserRepository.AdminUserView view) {
        return new ApiDtos.AdminUserDto(
                view.id().toString(), view.username(), view.nickname(), view.admin());
    }

    private static UUID parseId(String raw) {
        try {
            return UUID.fromString(raw);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID",
                    "Некорректный идентификатор пользователя");
        }
    }
}
