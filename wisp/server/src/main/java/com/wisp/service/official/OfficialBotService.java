package com.wisp.service.official;

import com.wisp.domain.Session;
import com.wisp.domain.User;
import com.wisp.media.DefaultAvatarService;
import com.wisp.repository.UserRepository;
import com.wisp.service.BotApiService;
import org.springframework.stereotype.Service;

import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.UUID;

@Service
public class OfficialBotService {

    private static final String OFFICIAL_USERNAME = "wisp_official";
    private static final String OFFICIAL_NICKNAME = "Wisp";
    private static final String OFFICIAL_DESCRIPTION =
            "Official Wisp bot that sends verification codes and confirmations.";
    private static final DateTimeFormatter TIME_FORMAT = DateTimeFormatter
            .ofPattern("yyyy-MM-dd HH:mm:ss")
            .withZone(ZoneId.systemDefault());

    private final UserRepository users;
    private final DefaultAvatarService avatars;
    private final BotApiService botApi;
    private final Object officialLock = new Object();

    public OfficialBotService(UserRepository users, DefaultAvatarService avatars, BotApiService botApi) {
        this.users = users;
        this.avatars = avatars;
        this.botApi = botApi;
    }

    public void onLogin(User user, Session session, String api) {
        User official = officialUser();
        if (official.id().equals(user.id())) {
            return;
        }
        botApi.sendFromUser(official.id(), user.id(), securityText(user, session, api));
    }

    private User officialUser() {
        synchronized (officialLock) {
            User existing = users.findByUsername(OFFICIAL_USERNAME).orElse(null);
            if (existing == null) {
                Instant now = Instant.now();
                User created = new User(
                        UUID.randomUUID(), OFFICIAL_USERNAME, OFFICIAL_NICKNAME,
                        OFFICIAL_DESCRIPTION, null, null, null,
                        null, null, avatars.randomColor(), now, now);
                users.create(created);
                avatars.generateForUser(created);
                return created;
            }
            if (!OFFICIAL_NICKNAME.equals(existing.nickname())
                    || !OFFICIAL_DESCRIPTION.equals(existing.bio())) {
                return users.updateProfile(
                                existing.id(),
                                new UserRepository.ProfilePatch(OFFICIAL_NICKNAME, null, OFFICIAL_DESCRIPTION),
                                Instant.now())
                        .orElse(existing);
            }
            return existing;
        }
    }

    private static String securityText(User user, Session session, String api) {
        return "Security login\n"
                + "User: " + user.username() + "\n"
                + "Device: " + value(session.device()) + "\n"
                + "Platform: " + value(session.platform()) + "\n"
                + "IP: " + value(session.ip()) + "\n"
                + "City: " + value(session.city()) + "\n"
                + "Time: " + TIME_FORMAT.format(Instant.now());
    }

    private static String value(String value) {
        return value == null || value.isBlank() ? "unknown" : value;
    }
}
