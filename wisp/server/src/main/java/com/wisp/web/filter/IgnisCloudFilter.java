package com.wisp.web.filter;

import com.wisp.crypto.IgnisCloudKeys;
import com.wisp.crypto.XChaCha20Poly1305;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.core.Ordered;
import org.springframework.core.annotation.Order;
import org.springframework.stereotype.Component;
import org.springframework.web.filter.OncePerRequestFilter;
import org.springframework.web.util.ContentCachingResponseWrapper;

import jakarta.servlet.FilterChain;
import jakarta.servlet.ReadListener;
import jakarta.servlet.ServletException;
import jakarta.servlet.ServletInputStream;
import jakarta.servlet.ServletRequest;
import jakarta.servlet.http.HttpServletRequest;
import jakarta.servlet.http.HttpServletRequestWrapper;
import jakarta.servlet.http.HttpServletResponse;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.Base64;

/**
 * Ignis Cloud — прикладное шифрование всего REST-канала (клиент↔сервер).
 *
 * Ключ выдаётся из chain key Noise-хендшейка WS-сессии (HKDF, salt "ignis-rest-v1")
 * и регистрируется по sid = WS session id. Формат: "ign2:" + base64(nonce24 || ct || tag),
 * XChaCha20-Poly1305, AAD = "<METHOD> <uri>".
 *
 * Покрывается всё: JSON-запросы/ответы, скачивание медиа/аватаров (ответ в ign2-конверте),
 * JSON-ответы multipart-загрузок. Содержимое multipart-частей шифруют сами клиенты
 * ("ign2:" внутри части, AAD = "part:<uri>"); расшифровка — IgnisCloudParts в контроллерах.
 * Запросы без заголовка X-Ignis-Cloud проходят в открытом виде (совместимость со старыми
 * клиентами и с ситуацией «сервер перезапущен, ключ ещё не переустановлен»).
 * Не шифруется: WS-апгрейд /api/v1/ws.
 */
@Component
@Order(Ordered.HIGHEST_PRECEDENCE)
public class IgnisCloudFilter extends OncePerRequestFilter {

    private static final Logger log = LoggerFactory.getLogger(IgnisCloudFilter.class);

    private static final String HEADER_CLOUD = "X-Ignis-Cloud";
    private static final String HEADER_SESSION = "X-Ignis-Session";
    private static final String MARKER = "ign2:";

    private final IgnisCloudKeys cloudKeys;

    public IgnisCloudFilter(IgnisCloudKeys cloudKeys) {
        this.cloudKeys = cloudKeys;
    }

    @Override
    protected boolean shouldNotFilter(HttpServletRequest request) {
        String uri = request.getRequestURI();
        if (uri.equals("/api/v1/ws")) {
            return true;
        }
        boolean apiOrMedia = uri.startsWith("/api/v1/") || uri.startsWith("/media/");
        if (!apiOrMedia) {
            return true;
        }
        // Канал без Ignis Cloud: pass-through (старые клиенты, <img> без заголовков).
        return request.getHeader(HEADER_CLOUD) == null;
    }

    @Override
    protected void doFilterInternal(HttpServletRequest request, HttpServletResponse response, FilterChain chain)
            throws ServletException, IOException {
        String sid = request.getHeader(HEADER_SESSION);
        byte[] key = sid == null ? null : cloudKeys.get(sid);
        if (key == null) {
            // неизвестная сессия (перезапуск сервера до переустановки Noise-канала):
            // не ломаем запрос, работаем в открытом виде
            chain.doFilter(request, response);
            return;
        }

        byte[] aad = (request.getMethod() + " " + request.getRequestURI())
                .getBytes(StandardCharsets.UTF_8);
        String contentType = request.getContentType();
        boolean multipart = contentType != null && contentType.toLowerCase().contains("multipart");
        // multipart: тело не трогаем (части расшифровывают контроллеры через IgnisCloudParts),
        // но JSON-ответ всё равно шифруем ниже. Важно: исходный request передаём как есть —
        // чтение тела здесь ломало бы Tomcat-парсинг частей (getParts читает исходный поток).
        HttpServletRequest actualRequest = multipart ? request : unwrapRequest(request, key, aad);
        if (actualRequest == null) {
            response.setStatus(HttpServletResponse.SC_BAD_REQUEST);
            response.setContentType("application/json");
            response.setCharacterEncoding("UTF-8");
            response.getWriter().write(
                    "{\"error\":{\"code\":\"IGNIS_CLOUD\",\"message\":\"Malformed Ignis Cloud payload\"}}");
            return;
        }

        ContentCachingResponseWrapper wrapped = new ContentCachingResponseWrapper(response);
        try {
            chain.doFilter(actualRequest, wrapped);
        } finally {
            sealResponse(response, wrapped, key, aad);
        }
    }

    /** Расшифровывает тело "ign2:..." или возвращает исходный request; null при повреждённом теле. */
    private HttpServletRequest unwrapRequest(HttpServletRequest request, byte[] key, byte[] aad) throws IOException {
        byte[] raw = request.getInputStream().readAllBytes();
        if (raw.length == 0) {
            return request;
        }
        String body = new String(raw, StandardCharsets.UTF_8);
        if (!body.startsWith(MARKER)) {
            // открытое тело при включённом Cloud — разрешаем (например, непокрытые клиенты)
            return new CachedBodyRequest(request, raw);
        }
        byte[] blob;
        try {
            blob = Base64.getDecoder().decode(body.substring(MARKER.length()).trim());
        } catch (IllegalArgumentException e) {
            return null;
        }
        byte[] plain = XChaCha20Poly1305.open(key, blob, aad);
        if (plain == null) {
            log.debug("ignis cloud: failed to open request body uri={}", request.getRequestURI());
            return null;
        }
        return new CachedBodyRequest(request, plain);
    }

    /**
     * Шифрует ЛЮБОЙ ответ (JSON, медиа, аватары) в ign2-конверт; клиент с активной
     * сессией расшифровывает. Content-Type сохраняется — клиент определяет тип
     * уже после расшифровки.
     */
    private void sealResponse(HttpServletResponse response, ContentCachingResponseWrapper wrapped,
                              byte[] key, byte[] aad) throws IOException {
        byte[] body = wrapped.getContentAsByteArray();
        if (body.length == 0) {
            wrapped.copyBodyToResponse();
            return;
        }
        String contentType = wrapped.getContentType();
        byte[] sealed = XChaCha20Poly1305.seal(key, XChaCha20Poly1305.randomNonce24(), aad, body);
        String payload = MARKER + Base64.getEncoder().encodeToString(sealed);
        byte[] out = payload.getBytes(StandardCharsets.UTF_8);
        wrapped.resetBuffer();
        if (contentType != null) {
            response.setContentType(contentType);
        }
        response.setContentLength(out.length);
        response.getOutputStream().write(out);
    }

    /** Request с телом из заранее прочитанного массива байт. */
    private static final class CachedBodyRequest extends HttpServletRequestWrapper {

        private final byte[] body;

        CachedBodyRequest(ServletRequest request, byte[] body) {
            super((HttpServletRequest) request);
            this.body = body;
        }

        @Override
        public ServletInputStream getInputStream() {
            ByteArrayInputStream buffer = new ByteArrayInputStream(body);
            return new ServletInputStream() {
                @Override
                public boolean isFinished() {
                    return buffer.available() == 0;
                }

                @Override
                public boolean isReady() {
                    return true;
                }

                @Override
                public void setReadListener(ReadListener listener) {
                    throw new UnsupportedOperationException();
                }

                @Override
                public int read() {
                    return buffer.read();
                }
            };
        }

        @Override
        public int getContentLength() {
            return body.length;
        }

        @Override
        public long getContentLengthLong() {
            return body.length;
        }
    }
}
