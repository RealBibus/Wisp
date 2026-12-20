package com.wisp.service;

import com.wisp.domain.ServiceToggle;
import com.wisp.error.ApiException;
import com.wisp.repository.ServiceToggleRepository;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

@Service
public class ServiceToggleService {

    public static final String LOGIN_TELEGRAM = "login_telegram";
    public static final String LOGIN_GITHUB = "login_github";
    public static final String LOGIN_SERVER_TOKEN = "login_server_token";
    public static final String SEND_MESSAGES = "send_messages";
    public static final String SEND_MEDIA = "send_media";
    public static final String EDIT_PROFILE = "edit_profile";
    public static final String CREATE_BOTS = "create_bots";
    public static final String WALLGEN = "wallgen";

    private static final List<String> ORDERED = List.of(
            LOGIN_TELEGRAM, LOGIN_GITHUB, LOGIN_SERVER_TOKEN,
            SEND_MESSAGES, SEND_MEDIA, EDIT_PROFILE, CREATE_BOTS, WALLGEN);
    private static final Set<String> KNOWN = Set.copyOf(ORDERED);

    private final ServiceToggleRepository repository;

    public ServiceToggleService(ServiceToggleRepository repository) {
        this.repository = repository;
    }

    public static boolean isKnown(String service) {
        return KNOWN.contains(service);
    }

    /** All known services with their current state (enabled by default). */
    public List<ServiceToggle> all() {
        Map<String, Boolean> stored = repository.findAll();
        List<ServiceToggle> result = new ArrayList<>(ORDERED.size());
        for (String service : ORDERED) {
            result.add(new ServiceToggle(service, stored.getOrDefault(service, true)));
        }
        return result;
    }

    /** Map of service -> enabled for client config; missing rows default to enabled. */
    public Map<String, Boolean> toggleMap() {
        Map<String, Boolean> stored = repository.findAll();
        Map<String, Boolean> result = new LinkedHashMap<>();
        for (String service : ORDERED) {
            result.put(service, stored.getOrDefault(service, true));
        }
        return result;
    }

    public boolean enabled(String service) {
        Boolean stored = repository.findEnabled(service);
        return stored == null || stored;
    }

    public void setEnabled(String service, boolean enabled) {
        if (!isKnown(service)) {
            throw new ApiException(HttpStatus.BAD_REQUEST, "UNKNOWN_SERVICE",
                    "Неизвестный сервис: " + service);
        }
        repository.setEnabled(service, enabled);
    }

    public void require(String service) {
        if (!enabled(service)) {
            throw ApiException.serviceDisabled(service);
        }
    }
}
