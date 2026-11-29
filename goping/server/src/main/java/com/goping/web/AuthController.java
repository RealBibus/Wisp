package com.goping.web;

import com.goping.error.ApiException;
import com.goping.github.GitHubLoginService;
import com.goping.security.RequestContext;
import com.goping.service.AuthService;
import com.goping.web.dto.ApiDtos;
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
    private final DtoMapper mapper;

    public AuthController(AuthService auth, GitHubLoginService github, DtoMapper mapper) {
        this.auth = auth;
        this.github = github;
        this.mapper = mapper;
    }

    /** Вход по серверному токену. Первый вызов активирует токен. */
    @PostMapping("/token")
    public ApiDtos.AuthResponse token(@RequestBody ApiDtos.ServerTokenLoginRequest request,
                                      HttpServletRequest httpRequest) {
        AuthService.AuthResult result = auth.loginWithServerToken(request.token(), meta(httpRequest));
        return mapper.auth(result);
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

    /** Начинает браузерный вход через GitHub. */
    @GetMapping("/github/start")
    public ApiDtos.GithubStartResponse githubStart() {
        GitHubLoginService.Start start = github.start();
        return new ApiDtos.GithubStartResponse(start.authorizeUrl(), start.state(), start.expiresAt());
    }

    /** Callback GitHub. Токены не выдаёт: клиент забирает их через poll. */
    @GetMapping(value = "/github/callback", produces = MediaType.TEXT_HTML_VALUE)
    public String githubCallback(@RequestParam(required = false) String code,
                                 @RequestParam(required = false) String state,
                                 @RequestParam(required = false) String error) {
        try {
            github.callback(code, state, error);
            return page(true, "GitHub подключён. Вернитесь в GoPing — вход завершится автоматически.");
        } catch (ApiException e) {
            return page(false, e.getMessage());
        }
    }

    /** Клиент опрашивает этот endpoint, пока пользователь подтверждает вход. */
    @GetMapping("/github/poll")
    public ApiDtos.GithubPollResponse githubPoll(@RequestParam String state,
                                                 HttpServletRequest httpRequest) {
        GitHubLoginService.Poll poll = github.poll(state, meta(httpRequest));
        if (!poll.ready()) {
            return new ApiDtos.GithubPollResponse("pending", null);
        }
        return new ApiDtos.GithubPollResponse("ready", mapper.auth(poll.result()));
    }

    private AuthService.SessionMeta meta(HttpServletRequest request) {
        return new AuthService.SessionMeta(
                request.getHeader("User-Agent"),
                RequestContext.clientIp(request)
        );
    }

    private String page(boolean success, String message) {
        String safe = HtmlUtils.htmlEscape(message == null ? "" : message);
        String color = success ? "#23A55A" : "#F23F43";
        String title = success ? "Готово" : "Не удалось войти";
        String label = success ? "Вход подтверждён" : "Ошибка входа";
        String icon = success
                ? "<svg viewBox='0 0 24 24' aria-hidden='true'><path d='M20 6 9 17l-5-5'/></svg>"
                : "<svg viewBox='0 0 24 24' aria-hidden='true'><path d='M12 8v5M12 17h.01M10.3 3.9 2.6 17.2A2 2 0 0 0 4.3 20h15.4a2 2 0 0 0 1.7-2.8L13.7 3.9a2 2 0 0 0-3.4 0Z'/></svg>";

        return """
                <!doctype html>
                <html lang="ru">
                <head>
                  <meta charset="utf-8">
                  <meta name="viewport" content="width=device-width,initial-scale=1">
                  <meta name="color-scheme" content="dark light">
                  <title>GoPing — GitHub</title>
                  <style>
                    *{box-sizing:border-box}
                    body{margin:0;min-height:100vh;display:grid;place-items:center;padding:24px;
                         background:radial-gradient(circle at 50% 0%,#202127 0%,#111214 58%,#0C0C0E 100%);
                         color:#F2F3F5;font:15px/1.55 "Segoe UI",system-ui,-apple-system,sans-serif}
                    main{width:min(440px,100%);padding:36px 34px 30px;text-align:center;
                         background:#1E1F22;border:1px solid #3A3C42;border-radius:18px;
                         box-shadow:0 24px 64px rgba(0,0,0,.45)}
                    .logo{width:52px;height:52px;display:grid;place-items:center;margin:0 auto 22px;
                          border-radius:16px;background:linear-gradient(135deg,#5865F2,#8B5CF6);
                          color:#fff;font-size:24px;font-weight:800;letter-spacing:-.04em}
                    .kicker{display:inline-flex;align-items:center;gap:7px;padding:5px 11px;
                            border:1px solid #3A3C42;border-radius:999px;background:#2B2D31;
                            color:#B5BAC1;font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase}
                    .kicker i{width:7px;height:7px;border-radius:50%;background:{COLOR}}
                    .icon{width:64px;height:64px;display:grid;place-items:center;margin:20px auto 14px;
                          border-radius:50%;background:{COLOR};color:#fff}
                    .icon svg{width:32px;height:32px;fill:none;stroke:currentColor;stroke-width:2.4;
                              stroke-linecap:round;stroke-linejoin:round}
                    h1{margin:0;font-size:24px;font-weight:650;letter-spacing:-.02em}
                    p{margin:10px 0 0;color:#B5BAC1}
                    .hint{margin-top:20px;padding-top:18px;border-top:1px solid #3A3C42;
                          color:#949BA4;font-size:12px}
                    button{height:38px;margin-top:22px;padding:0 18px;border:1px solid #3A3C42;
                           border-radius:10px;background:#2B2D31;color:#F2F3F5;
                           font:600 13px "Segoe UI",system-ui,sans-serif;cursor:pointer}
                    button:hover{background:#3A3C42}
                  </style>
                </head>
                <body>
                  <main>
                    <div class="logo">G</div>
                    <div class="kicker"><i></i>{LABEL}</div>
                    <div class="icon">{ICON}</div>
                    <h1>{TITLE}</h1>
                    <p>{MESSAGE}</p>
                    <div class="hint">GoPing · локальный мессенджер для вас и ваших друзей</div>
                    <button type="button" onclick="window.close()">Закрыть это окно</button>
                  </main>
                </body>
                </html>
                """
                        .replace("{COLOR}", color)
                        .replace("{LABEL}", label)
                        .replace("{ICON}", icon)
                        .replace("{TITLE}", title)
                        .replace("{MESSAGE}", safe);
    }
}
