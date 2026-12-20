package com.wisp.domain;

/** Global service toggle state (see service_toggles table). */
public record ServiceToggle(String service, boolean enabled) {
}
