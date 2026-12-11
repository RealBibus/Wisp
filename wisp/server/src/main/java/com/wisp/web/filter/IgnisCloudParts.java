package com.wisp.web.filter;

import com.wisp.crypto.IgnisCloudKeys;
import com.wisp.crypto.XChaCha20Poly1305;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.multipart.MultipartFile;

import jakarta.servlet.http.HttpServletRequest;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.Base64;

/**
 * Расшифровка содержимого multipart-частей, зашифрованных клиентами Ignis Cloud.
 * Клиент кладёт в часть "ign2:" + base64(nonce24 || ct || tag) c ключом своей
 * WS-сессии; AAD = "part:<uri запроса>". Части без конверта (старые клиенты)
 * возвращаются как есть.
 */
@Component
public class IgnisCloudParts {

    private static final Logger log = LoggerFactory.getLogger(IgnisCloudParts.class);
    private static final String MARKER = "ign2:";
    public static final String PART_AAD_PREFIX = "part:";

    private final IgnisCloudKeys cloudKeys;

    public IgnisCloudParts(IgnisCloudKeys cloudKeys) {
        this.cloudKeys = cloudKeys;
    }

    /** Читает часть и расшифровывает ign2-конверт; открытые части проходят без изменений. */
    public byte[] read(HttpServletRequest request, MultipartFile part) throws IOException {
        return openPartBytes(request, part.getBytes());
    }

    /**
     * Возвращает часть с расшифрованным содержимым (или исходную, если часть
     * не в конверте). Удобно для контроллеров, передающих часть дальше в сервисы.
     */
    public MultipartFile wrap(HttpServletRequest request, MultipartFile part) throws IOException {
        byte[] raw = part.getBytes();
        String head = raw.length <= MARKER.length() ? "" :
                new String(raw, 0, MARKER.length(), StandardCharsets.US_ASCII);
        if (!MARKER.equals(head)) {
            return part;
        }
        byte[] plain = openPartBytes(request, raw);
        return new DecryptedPart(part, plain);
    }

    private byte[] openPartBytes(HttpServletRequest request, byte[] raw) throws IOException {
        if (raw.length <= MARKER.length()) {
            return raw;
        }
        String head = new String(raw, 0, MARKER.length(), StandardCharsets.US_ASCII);
        if (!MARKER.equals(head)) {
            return raw;
        }
        String sid = request.getHeader("X-Ignis-Session");
        byte[] key = sid == null ? null : cloudKeys.get(sid);
        if (key == null) {
            log.debug("ignis cloud: encrypted part without session uri={}", request.getRequestURI());
            return raw;
        }
        byte[] blob;
        try {
            blob = Base64.getDecoder().decode(
                    new String(raw, MARKER.length(), raw.length - MARKER.length(), StandardCharsets.US_ASCII).trim());
        } catch (IllegalArgumentException e) {
            return raw;
        }
        byte[] aad = (PART_AAD_PREFIX + request.getRequestURI()).getBytes(StandardCharsets.UTF_8);
        byte[] plain = XChaCha20Poly1305.open(key, blob, aad);
        if (plain == null) {
            log.debug("ignis cloud: failed to open part uri={}", request.getRequestURI());
            return raw;
        }
        return plain;
    }

    private static final class DecryptedPart implements MultipartFile {

        private final MultipartFile origin;
        private final byte[] plain;

        DecryptedPart(MultipartFile origin, byte[] plain) {
            this.origin = origin;
            this.plain = plain;
        }

        @Override public String getName() { return origin.getName(); }
        @Override public String getOriginalFilename() { return origin.getOriginalFilename(); }
        @Override public String getContentType() { return origin.getContentType(); }
        @Override public boolean isEmpty() { return plain.length == 0; }
        @Override public long getSize() { return plain.length; }
        @Override public byte[] getBytes() { return plain; }
        @Override public java.io.InputStream getInputStream() { return new java.io.ByteArrayInputStream(plain); }
        @Override public void transferTo(java.io.File dest) throws IOException {
            java.nio.file.Files.write(dest.toPath(), plain);
        }
    }
}
