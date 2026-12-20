package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.security.RequestContext;
import com.wisp.service.WallpaperService;
import com.wisp.web.dto.WallpaperDto;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;

import java.util.UUID;

@RestController
@RequestMapping("/api/v1/wallpapers")
public class WallpaperController {

    private final WallpaperService wallpapers;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public WallpaperController(WallpaperService wallpapers,
                               com.wisp.service.ServiceToggleService serviceToggles) {
        this.wallpapers = wallpapers;
        this.serviceToggles = serviceToggles;
    }

    @GetMapping
    public WallpaperDto.ListResponse list() {
        serviceToggles.require(com.wisp.service.ServiceToggleService.WALLGEN);
        return new WallpaperDto.ListResponse(wallpapers.list());
    }

    @PostMapping
    @ResponseStatus(HttpStatus.CREATED)
    public WallpaperDto publish(@RequestBody(required = false) WallpaperDto.CreateRequest body,
                                HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.WALLGEN);
        return wallpapers.publish(RequestContext.userId(request), body);
    }

    @PostMapping("/{id}/download")
    public WallpaperDto.DownloadResponse download(@PathVariable String id) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.WALLGEN);
        return wallpapers.download(parseId(id));
    }

    @DeleteMapping("/{id}")
    @ResponseStatus(HttpStatus.NO_CONTENT)
    public void delete(@PathVariable String id, HttpServletRequest request) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.WALLGEN);
        wallpapers.delete(RequestContext.userId(request), parseId(id));
    }

    private static UUID parseId(String value) {
        try {
            return UUID.fromString(value);
        } catch (IllegalArgumentException e) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "INVALID_ID", "Некорректный идентификатор обоев");
        }
    }
}
