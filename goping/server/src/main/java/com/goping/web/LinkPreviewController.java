package com.goping.web;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.goping.web.dto.ApiDtos;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;
import org.springframework.web.util.HtmlUtils;

import java.io.InputStream;
import java.net.Inet4Address;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ProxySelector;
import java.net.URI;
import java.net.URLEncoder;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.Charset;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Fetches Open Graph metadata for a link so the browser client can render the
 * same embed card the desktop client builds. The fetch has to happen here: a
 * page in a browser cannot read cross-origin HTML because of CORS.
 */
@RestController
@RequestMapping("/api/v1/link-preview")
public class LinkPreviewController {

    private static final Logger log = LoggerFactory.getLogger(LinkPreviewController.class);

    private static final int MAX_BYTES = 2 * 1024 * 1024;
    private static final long HIT_TTL_MS = 60L * 60_000;
    private static final long MISS_TTL_MS = 5L * 60_000;
    private static final int MAX_CACHE = 256;

    private static final Pattern META_TAG = Pattern.compile("<meta\\s+[^>]*>", Pattern.CASE_INSENSITIVE);
    private static final Pattern ATTRIBUTE = Pattern.compile(
            "([a-zA-Z_:][-a-zA-Z0-9_:.]*)\\s*=\\s*(\"([^\"]*)\"|'([^']*)'|([^\\s\"'>]+))");
    private static final Pattern TITLE_TAG = Pattern.compile(
            "<title[^>]*>(.*?)</title>", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern CHARSET = Pattern.compile(
            "charset\\s*=\\s*[\"']?([a-zA-Z0-9._-]+)", Pattern.CASE_INSENSITIVE);
    private static final Pattern WHITESPACE = Pattern.compile("\\s+");
    private static final Pattern TAGS = Pattern.compile("<[^>]+>");

    private static final HttpClient CLIENT = HttpClient.newBuilder()
            .connectTimeout(Duration.ofSeconds(5))
            .followRedirects(HttpClient.Redirect.NEVER)
            .build();

    private record Cached(ApiDtos.LinkPreviewDto preview, long expiresAt) {
    }

    private final ObjectMapper json;
    private final Map<String, Cached> cache = new ConcurrentHashMap<>();
    /**
     * Optional HTTP proxy used only when the direct fetch fails. Desktop has the
     * same fallback (local v2rayN/clash inbound), which is what makes YouTube
     * previews work on networks where google domains are blocked.
     */
    private final HttpClient proxyClient;

    public LinkPreviewController(ObjectMapper json,
            @Value("${app.link-preview-proxy:}") String proxyUrl) {
        this.json = json;
        this.proxyClient = buildProxy(proxyUrl);
        log.info("link preview proxy: {}",
                proxyUrl == null || proxyUrl.isBlank() ? "(none, direct only)" : proxyUrl.trim());
    }

    private static HttpClient buildProxy(String proxyUrl) {
        if (proxyUrl == null || proxyUrl.isBlank()) return null;
        try {
            URI uri = URI.create(proxyUrl.trim());
            if (uri.getHost() == null || uri.getPort() <= 0) return null;
            return HttpClient.newBuilder()
                    .connectTimeout(Duration.ofSeconds(5))
                    .followRedirects(HttpClient.Redirect.NEVER)
                    .proxy(ProxySelector.of(new InetSocketAddress(uri.getHost(), uri.getPort())))
                    .build();
        } catch (Exception e) {
            log.warn("invalid link preview proxy {}: {}", proxyUrl, e.toString());
            return null;
        }
    }

    @GetMapping
    public ResponseEntity<ApiDtos.LinkPreviewDto> preview(@RequestParam("url") String rawUrl) {
        String url = normalize(rawUrl);
        if (url == null) return ResponseEntity.badRequest().build();

        Cached cached = cache.get(url);
        if (cached != null && cached.expiresAt() > System.currentTimeMillis()) {
            return cached.preview() == null
                    ? ResponseEntity.notFound().build()
                    : ResponseEntity.ok(cached.preview());
        }

        ApiDtos.LinkPreviewDto preview = fetch(url);

        if (cache.size() >= MAX_CACHE) cache.clear();
        cache.put(url, new Cached(preview,
                System.currentTimeMillis() + (preview == null ? MISS_TTL_MS : HIT_TTL_MS)));
        return preview == null ? ResponseEntity.notFound().build() : ResponseEntity.ok(preview);
    }

    private static String normalize(String rawUrl) {
        String value = rawUrl == null ? "" : rawUrl.trim();
        if (value.isEmpty() || value.length() > 2048) return null;
        if (value.regionMatches(true, 0, "www.", 0, 4)) value = "https://" + value;
        try {
            URI uri = new URI(value);
            String scheme = uri.getScheme();
            if (scheme == null
                    || (!scheme.equalsIgnoreCase("http") && !scheme.equalsIgnoreCase("https"))) return null;
            if (uri.getHost() == null || uri.getHost().isBlank()) return null;
            return uri.toString();
        } catch (Exception e) {
            return null;
        }
    }

    private ApiDtos.LinkPreviewDto fetch(String url) {
        ApiDtos.LinkPreviewDto direct = fetchWith(CLIENT, false, url);
        if (direct != null || proxyClient == null) return direct;
        // Direct internet is commonly unreachable (blocked DNS, local VPN
        // setups). Retry once through the configured local proxy.
        log.debug("link preview direct failed, retrying via proxy url={}", url);
        return fetchWith(proxyClient, true, url);
    }

    private ApiDtos.LinkPreviewDto fetchWith(HttpClient client, boolean viaProxy, String url) {
        try {
            URI uri = URI.create(url);

            // YouTube serves an empty shell page to non-browser clients, so metadata
            // comes from the oEmbed API instead (also confirms the video exists).
            String videoId = youtubeId(uri);
            if (videoId != null) {
                ApiDtos.LinkPreviewDto youtube = youtubePreview(client, url, videoId);
                if (youtube != null) return youtube;
            }

            HttpResponse<InputStream> response = get(client, uri, 0);
            InputStream body = response.body();
            try {
                int status = response.statusCode();
                if (status < 200 || status >= 300) return null;

                String contentType = response.headers().firstValue("content-type").orElse("");
                String lowerType = contentType.toLowerCase(Locale.ROOT);
                if (!lowerType.isEmpty() && !lowerType.contains("text/html")) return null;

                byte[] bytes = body.readNBytes(MAX_BYTES);
                if (bytes.length == 0) return null;

                String html = new String(bytes, charsetOf(contentType));
                Map<String, String> meta = metaTags(html);

                String title = firstNonBlank(
                        meta.get("og:title"), meta.get("twitter:title"), meta.get("title"));
                if (title == null) {
                    Matcher titleTag = TITLE_TAG.matcher(html);
                    if (titleTag.find()) title = titleTag.group(1);
                }
                title = cleanText(title);
                if (title == null) return null;

                String image = firstNonBlank(
                        meta.get("og:image"), meta.get("og:image:url"),
                        meta.get("twitter:image"), meta.get("twitter:image:src"));
                String thumbnail = resolveImage(uri, image);
                return new ApiDtos.LinkPreviewDto(url, hostOf(uri), title, thumbnail);
            } finally {
                body.close();
            }
        } catch (Exception e) {
            log.debug("link preview failed url={} via={} error={}", url,
                    viaProxy ? "proxy" : "direct", e.toString());
            return null;
        }
    }

    /**
     * Fetches the URL while validating every redirect target. Following
     * redirects inside HttpClient would let a public host bounce the request to
     * localhost, which is exactly the SSRF hole we want to avoid.
     */
    private static HttpResponse<InputStream> get(HttpClient client, URI uri, int hop) throws Exception {
        if (hop > 3) throw new IllegalArgumentException("too many redirects");
        ensurePublicHost(uri);

        HttpRequest request = HttpRequest.newBuilder(uri)
                .timeout(Duration.ofSeconds(8))
                .header("User-Agent", "Mozilla/5.0 (compatible; GoPingBot/1.2; +link-preview)")
                .header("Accept", "text/html,application/xhtml+xml")
                .GET()
                .build();
        HttpResponse<InputStream> response = client.send(request, HttpResponse.BodyHandlers.ofInputStream());

        int status = response.statusCode();
        if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
            response.body().close();
            String location = response.headers().firstValue("location").orElse(null);
            if (location == null || location.isBlank()) {
                throw new IllegalArgumentException("redirect without location");
            }
            return get(client, uri.resolve(location), hop + 1);
        }
        return response;
    }

    private ApiDtos.LinkPreviewDto youtubePreview(HttpClient client, String url, String videoId) {
        try {
            String target = "https://www.youtube.com/oembed?url="
                    + URLEncoder.encode("https://www.youtube.com/watch?v=" + videoId, StandardCharsets.UTF_8)
                    + "&format=json";
            HttpRequest request = HttpRequest.newBuilder(URI.create(target))
                    .timeout(Duration.ofSeconds(6))
                    .header("Accept", "application/json")
                    .GET()
                    .build();
            HttpResponse<String> response = client.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
            if (response.statusCode() < 200 || response.statusCode() >= 300) return null;

            JsonNode node = json.readTree(response.body());
            String title = cleanText(node.path("title").asText(""));
            if (title == null) return null;
            return new ApiDtos.LinkPreviewDto(url, "youtube.com", title,
                    "https://i.ytimg.com/vi/" + videoId + "/maxresdefault.jpg");
        } catch (Exception e) {
            log.debug("youtube oembed failed url={} error={}", url, e.toString());
            return null;
        }
    }

    private static String youtubeId(URI uri) {
        String host = uri.getHost() == null ? "" : uri.getHost().toLowerCase(Locale.ROOT);
        String path = uri.getPath() == null ? "" : uri.getPath();

        if (host.equals("youtu.be")) {
            String id = path.startsWith("/") ? path.substring(1) : path;
            int slash = id.indexOf('/');
            if (slash >= 0) id = id.substring(0, slash);
            return id.isBlank() ? null : id;
        }

        if (host.equals("youtube.com") || host.endsWith(".youtube.com")) {
            if (path.equals("/watch")) {
                String query = uri.getRawQuery() == null ? "" : uri.getRawQuery();
                for (String pair : query.split("&")) {
                    int equals = pair.indexOf('=');
                    if (equals > 0 && pair.substring(0, equals).equals("v")) {
                        String id = pair.substring(equals + 1);
                        return id.isBlank() ? null : id;
                    }
                }
            }
            for (String prefix : List.of("/shorts/", "/embed/", "/v/")) {
                if (path.startsWith(prefix)) {
                    String id = path.substring(prefix.length());
                    int slash = id.indexOf('/');
                    if (slash >= 0) id = id.substring(0, slash);
                    return id.isBlank() ? null : id;
                }
            }
        }
        return null;
    }

    private static Map<String, String> metaTags(String html) {
        Map<String, String> values = new HashMap<>();
        Matcher tags = META_TAG.matcher(html);
        int count = 0;
        while (tags.find() && count++ < 500) {
            Map<String, String> attributes = attributes(tags.group());
            String key = firstNonBlank(attributes.get("property"), attributes.get("name"));
            String content = attributes.get("content");
            if (key != null && content != null) {
                values.putIfAbsent(key.toLowerCase(Locale.ROOT), content);
            }
        }
        return values;
    }

    private static Map<String, String> attributes(String tag) {
        Map<String, String> attributes = new HashMap<>();
        Matcher matcher = ATTRIBUTE.matcher(tag);
        while (matcher.find()) {
            String key = matcher.group(1).toLowerCase(Locale.ROOT);
            String value = matcher.group(3) != null ? matcher.group(3)
                    : matcher.group(4) != null ? matcher.group(4)
                    : matcher.group(5);
            if (value != null) attributes.putIfAbsent(key, value);
        }
        return attributes;
    }

    private static String cleanText(String value) {
        if (value == null) return null;
        String text = HtmlUtils.htmlUnescape(value);
        text = TAGS.matcher(text).replaceAll(" ");
        text = WHITESPACE.matcher(text).replaceAll(" ").trim();
        if (text.isEmpty()) return null;
        return text.length() > 160 ? text.substring(0, 157) + "…" : text;
    }

    private static String resolveImage(URI base, String image) {
        if (image == null) return null;
        String value = HtmlUtils.htmlUnescape(image).trim();
        if (value.isEmpty()) return null;
        try {
            URI resolved = URI.create(value);
            if (!resolved.isAbsolute()) resolved = base.resolve(resolved);
            String scheme = resolved.getScheme();
            if (scheme == null
                    || (!scheme.equalsIgnoreCase("http") && !scheme.equalsIgnoreCase("https"))) return null;
            String result = resolved.toString();
            return result.length() <= 2000 ? result : null;
        } catch (Exception e) {
            return null;
        }
    }

    private static String hostOf(URI uri) {
        String host = uri.getHost() == null ? "" : uri.getHost().toLowerCase(Locale.ROOT);
        return host.startsWith("www.") ? host.substring(4) : host;
    }

    private static Charset charsetOf(String contentType) {
        Matcher matcher = CHARSET.matcher(contentType);
        if (matcher.find()) {
            try {
                return Charset.forName(matcher.group(1));
            } catch (Exception ignored) {
                // Unknown charset: UTF-8 is the safest fallback for modern pages.
            }
        }
        return StandardCharsets.UTF_8;
    }

    private static String firstNonBlank(String... values) {
        for (String value : values) {
            if (value != null && !value.isBlank()) return value;
        }
        return null;
    }

    /** Rejects localhost, LAN and link-local targets before a request is sent. */
    private static void ensurePublicHost(URI uri) throws Exception {
        String host = uri.getHost();
        if (host == null || host.isBlank()) throw new IllegalArgumentException("missing host");
        String lower = host.toLowerCase(Locale.ROOT);
        if (lower.equals("localhost") || lower.endsWith(".localhost")
                || lower.endsWith(".local") || lower.endsWith(".internal")) {
            throw new IllegalArgumentException("private host");
        }
        for (InetAddress address : InetAddress.getAllByName(host)) {
            if (isPrivate(address)) throw new IllegalArgumentException("private address");
        }
    }

    private static boolean isPrivate(InetAddress address) {
        if (address.isAnyLocalAddress() || address.isLoopbackAddress()
                || address.isLinkLocalAddress() || address.isSiteLocalAddress()
                || address.isMulticastAddress()) {
            return true;
        }
        byte[] bytes = address.getAddress();
        if (address instanceof Inet4Address) {
            int first = bytes[0] & 0xff;
            int second = bytes[1] & 0xff;
            // 0.0.0.0/8 and carrier-grade NAT 100.64.0.0/10.
            return first == 0 || (first == 100 && second >= 64 && second <= 127);
        }
        if (address instanceof Inet6Address) {
            // fc00::/7 unique-local addresses.
            return (bytes[0] & 0xfe) == 0xfc;
        }
        return false;
    }
}
