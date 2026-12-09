package com.goping.web.filter;

import com.fasterxml.jackson.databind.ObjectMapper;
import com.goping.config.AppProperties;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.mock.web.MockFilterChain;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.mock.web.MockHttpServletResponse;

import java.time.Duration;
import java.util.List;

import static org.assertj.core.api.Assertions.assertThat;

class RateLimitFilterTest {

    private RateLimitFilter filter;

    @BeforeEach
    void setUp() {
        AppProperties properties = new AppProperties(
                "./data.db", "integration-secret-at-least-32-characters-long", "goping",
                Duration.ofMinutes(15), Duration.ofDays(30), "./uploads", "",
                5L * 1024 * 1024, 2, 2, List.of("*"), true, true,
                "", "", "", "", "", "read:user", "", "", 4000, 300, 0, 50L * 1024 * 1024, 400);
        filter = new RateLimitFilter(new ObjectMapper(), properties);
    }

    @Test
    void githubPollUsesItsOwnBucket() throws Exception {
        for (int i = 0; i < 2; i++) {
            assertThat(call("/api/v1/auth/token")).isEqualTo(200);
        }
        assertThat(call("/api/v1/auth/token")).isEqualTo(429);

        assertThat(call("/api/v1/auth/github/poll?state=x")).isEqualTo(200);
    }

    @Test
    void pollBucketAllowsFrequentPolling() throws Exception {
        for (int i = 0; i < 120; i++) {
            assertThat(call("/api/v1/auth/github/poll?state=x")).isEqualTo(200);
        }
        assertThat(call("/api/v1/auth/github/poll?state=x")).isEqualTo(429);
    }

    @Test
    void optionsRequestsBypassLimits() throws Exception {
        MockHttpServletRequest request = request("/api/v1/auth/token", "OPTIONS");
        MockHttpServletResponse response = new MockHttpServletResponse();
        filter.doFilter(request, response, new MockFilterChain());
        assertThat(response.getStatus()).isEqualTo(200);
        // OPTIONS must not consume the auth bucket.
        for (int i = 0; i < 2; i++) {
            assertThat(call("/api/v1/auth/token")).isEqualTo(200);
        }
        assertThat(call("/api/v1/auth/token")).isEqualTo(429);
    }

    private int call(String path) throws Exception {
        MockHttpServletRequest request = request(path, "GET");
        MockHttpServletResponse response = new MockHttpServletResponse();
        filter.doFilter(request, response, new MockFilterChain());
        return response.getStatus();
    }

    private MockHttpServletRequest request(String path, String method) {
        String uri = path;
        int query = path.indexOf('?');
        if (query >= 0) {
            uri = path.substring(0, query);
        }
        MockHttpServletRequest request = new MockHttpServletRequest(method, uri);
        if (query >= 0) {
            request.setQueryString(path.substring(query + 1));
        }
        request.setRemoteAddr("10.20.30.40");
        return request;
    }
}
