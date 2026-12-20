package com.wisp.web;

import com.wisp.error.ApiException;
import com.wisp.github.GitHubLoginService;
import com.wisp.security.RequestContext;
import com.wisp.service.AuthService;
import com.wisp.web.dto.ApiDtos;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.ResponseStatus;
import org.springframework.web.bind.annotation.RestController;
import org.springframework.web.util.HtmlUtils;

@RestController
@RequestMapping("/api/v1/auth")
public class AuthController {

    private final AuthService auth;
    private final GitHubLoginService github;
    private final com.wisp.telegram.TelegramLoginService telegram;
    private final com.wisp.telegram.TelegramWidgetService widget;
    private final DtoMapper mapper;
    private final com.wisp.service.ServiceToggleService serviceToggles;

    public AuthController(AuthService auth, GitHubLoginService github,
                          com.wisp.telegram.TelegramLoginService telegram,
                          com.wisp.telegram.TelegramWidgetService widget, DtoMapper mapper,
                          com.wisp.service.ServiceToggleService serviceToggles) {
        this.auth = auth;
        this.github = github;
        this.telegram = telegram;
        this.widget = widget;
        this.mapper = mapper;
        this.serviceToggles = serviceToggles;
    }


    @PostMapping("/token")
    public ApiDtos.AuthResponse token(@RequestBody ApiDtos.ServerTokenLoginRequest request,
                                      HttpServletRequest httpRequest) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_SERVER_TOKEN);
        AuthService.AuthResult result = auth.loginWithServerToken(request.token(), meta(httpRequest));
        return mapper.auth(result);
    }

    @PostMapping("/telegram")
    public ApiDtos.AuthResponse telegram(@RequestBody ApiDtos.TelegramWidgetLoginRequest request,
                                         HttpServletRequest httpRequest) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_TELEGRAM);
        return mapper.auth(widget.login(request, meta(httpRequest)));
    }

    @PostMapping("/refresh")
    public ApiDtos.AuthResponse refresh(@RequestBody ApiDtos.RefreshRequest request,
                                        HttpServletRequest httpRequest) {
        AuthService.AuthResult result = auth.refresh(request.refreshToken(), meta(httpRequest));
        return mapper.auth(result);
    }

    @PostMapping("/logout")
    @ResponseStatus(HttpStatus.NO_CONTENT)
    public void logout(@RequestBody ApiDtos.RefreshRequest request) {
        auth.logout(request.refreshToken());
    }


    @GetMapping("/github/start")
    public ApiDtos.GithubStartResponse githubStart() {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_GITHUB);
        GitHubLoginService.Start start = github.start();
        return new ApiDtos.GithubStartResponse(start.authorizeUrl(), start.state(), start.expiresAt());
    }


    @GetMapping(value = "/github/callback", produces = MediaType.TEXT_HTML_VALUE)
    public String githubCallback(@RequestParam(required = false) String code,
                                 @RequestParam(required = false) String state,
                                 @RequestParam(required = false) String error) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_GITHUB);
        try {
            github.callback(code, state, error);
            return page(true, "GitHub подключён. Вернитесь в Wisp — вход завершится автоматически.");
        } catch (ApiException e) {
            return page(false, e.getMessage());
        }
    }


    @GetMapping("/github/poll")
    public ApiDtos.GithubPollResponse githubPoll(@RequestParam String state,
                                                 HttpServletRequest httpRequest) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_GITHUB);
        GitHubLoginService.Poll poll = github.poll(state, meta(httpRequest));
        if (!poll.ready()) {
            return new ApiDtos.GithubPollResponse("pending", null);
        }
        return new ApiDtos.GithubPollResponse("ready", mapper.auth(poll.result()));
    }


    @GetMapping("/telegram/start")
    public ApiDtos.TelegramStartResponse telegramStart() {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_TELEGRAM);
        com.wisp.telegram.TelegramLoginService.Start start = telegram.start();
        return new ApiDtos.TelegramStartResponse(start.link(), start.state(), start.expiresAt());
    }


    @GetMapping("/telegram/poll")
    public ApiDtos.TelegramPollResponse telegramPoll(@RequestParam String state,
                                                     HttpServletRequest httpRequest) {
        serviceToggles.require(com.wisp.service.ServiceToggleService.LOGIN_TELEGRAM);
        com.wisp.telegram.TelegramLoginService.Poll poll = telegram.poll(state, meta(httpRequest));
        if (!poll.ready()) {
            return new ApiDtos.TelegramPollResponse("pending", null);
        }
        return new ApiDtos.TelegramPollResponse("ready", mapper.auth(poll.result()));
    }

    private AuthService.SessionMeta meta(HttpServletRequest request) {
        String userAgent = request.getHeader("User-Agent");
        String device = firstHeader(request, "X-Device", "Device");
        String platform = firstHeader(request, "X-Platform", "Platform");
        if (device == null || device.isBlank()) {
            device = deviceFromUserAgent(userAgent);
        }
        if (platform == null || platform.isBlank()) {
            platform = platformFromUserAgent(userAgent);
        }
        String city = firstHeader(request, "X-City", "CF-IPCity", "X-Geo-City");
        String api = firstHeader(request, "X-Client-API");
        String ip = RequestContext.clientIp(request);
        if ((city == null || city.isBlank()) && "127.0.0.1".equals(ip)) city = "Local";
        return new AuthService.SessionMeta(
                userAgent,
                ip,
                device,
                platform,
                city,
                api
        );
    }

    private static String firstHeader(HttpServletRequest request, String... names) {
        for (String name : names) {
            String value = request.getHeader(name);
            if (value != null && !value.isBlank()) {
                return value.trim();
            }
        }
        return null;
    }

    private static String deviceFromUserAgent(String userAgent) {
        if (userAgent == null || userAgent.isBlank()) {
            return "";
        }
        String lower = userAgent.toLowerCase(java.util.Locale.ROOT);
        if (lower.contains("ipad") || lower.contains("tablet")) {
            return "tablet";
        }
        if (lower.contains("mobile") || lower.contains("iphone") || lower.contains("android")) {
            return "mobile";
        }
        return "desktop";
    }

    private static String platformFromUserAgent(String userAgent) {
        if (userAgent == null || userAgent.isBlank()) {
            return "";
        }
        String lower = userAgent.toLowerCase(java.util.Locale.ROOT);
        if (lower.contains("windows")) return "windows";
        if (lower.contains("android")) return "android";
        if (lower.contains("iphone") || lower.contains("ipad") || lower.contains("ios")) return "ios";
        if (lower.contains("mac os") || lower.contains("macintosh")) return "macos";
        if (lower.contains("linux")) return "linux";
        return "";
    }

    private String page(boolean success, String message) {
        String safe = HtmlUtils.htmlEscape(message == null ? "" : message);
        String accent = success ? "#2DBE60" : "#E5484D";
        String title = success ? "Вход выполнен" : "Вход не удался";

        return """
                <!doctype html>
                <html lang="ru">
                <head>
                  <meta charset="utf-8">
                  <meta name="viewport" content="width=device-width,initial-scale=1">
                  <meta name="color-scheme" content="dark">
                  <title>Wisp</title>
                  <style>
                    *{box-sizing:border-box}
                    html,body{height:100%}
                    body{margin:0;display:grid;place-items:center;background:#0E0F11;color:#ECEDEE;
                         font:15px/1.6 "Segoe UI",system-ui,-apple-system,sans-serif;
                         -webkit-font-smoothing:antialiased}
                    .wrap{width:min(400px,calc(100% - 48px));text-align:center}
                    .mark{display:inline-grid;place-items:center;width:64px;height:64px;border-radius:20px;
                          background:#17181B;border:1px solid #26282C;margin-bottom:22px;position:relative}
                    .mark span{font-size:26px;font-weight:800;letter-spacing:-.05em;color:#ECEDEE}
                    .mark::after{content:"";position:absolute;right:-2px;bottom:-2px;width:16px;height:16px;
                                 border-radius:50%;background:{ACCENT};border:3px solid #0E0F11}
                    h1{margin:0 0 6px;font-size:21px;font-weight:650;letter-spacing:-.01em}
                    p{margin:0;color:#9BA0A6;font-size:14px}
                    .back{display:inline-block;margin-top:28px;padding:9px 20px;border-radius:10px;
                          border:1px solid #26282C;background:#17181B;color:#ECEDEE;
                          font-size:13px;font-weight:600;cursor:pointer;
                          transition:background .15s ease,border-color .15s ease}
                    .back:hover{background:#1F2125;border-color:#33363C}
                    .foot{margin-top:36px;font-size:11.5px;letter-spacing:.02em;color:#565A60}
                  </style>
                </head>
                <body>
                  <div class="wrap">
                    <div class="mark"><span>G</span></div>
                    <h1>{TITLE}</h1>
                    <p>{MESSAGE}</p>
                    <button class="back" type="button" onclick="window.close()">Вернуться в Wisp</button>
                    <div class="foot">Wisp · мессенджер для звонков и чатов</div>
                  </div>
                </body>
                </html>
                """
                .replace("{ACCENT}", accent)
                .replace("{TITLE}", title)
                .replace("{MESSAGE}", safe);
    }
}
