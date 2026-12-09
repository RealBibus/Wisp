package com.goping.service;

import com.goping.repository.UserRepository;
import jakarta.annotation.PostConstruct;
import org.springframework.stereotype.Service;

import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Онлайн и «печатает». Онлайн = активная WS-сессия (или свежий heartbeat).
 * «Last seen» хранится в БД (users.last_seen_at): переживает рестарт сервера,
 * в памяти держится кэш с write-through (запись в БД не чаще раза в 15 секунд,
 * кроме форс-точек — отключение, вход/выход из невидимости).
 */
@Service
public class PresenceService {

    // Клиенты шлют ping каждые 15 секунд; TTL держит два пропущенных пинга.
    private static final Duration HEARTBEAT_TTL = Duration.ofSeconds(45);
    private static final Duration TYPING_TTL = Duration.ofSeconds(5);

    private final Set<UUID> socketOnline = ConcurrentHashMap.newKeySet();
    private final ConcurrentHashMap<UUID, Instant> lastSeen = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<UUID, Instant> persistedAt = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<UUID, Instant> heartbeatUntil = new ConcurrentHashMap<>();
    /** chatId → (userId → typingUntil) */
    private final ConcurrentHashMap<UUID, ConcurrentHashMap<UUID, Instant>> typing =
            new ConcurrentHashMap<>();

    /** Ручной статус пользователя (как в Discord): idle / dnd / invisible + срок. */
    private record ManualStatus(String status, Instant until, Instant since) {
        boolean expired(Instant now) {
            return until != null && !until.isAfter(now);
        }
    }

    private final ConcurrentHashMap<UUID, ManualStatus> manualStatuses = new ConcurrentHashMap<>();

    private static final Duration PERSIST_INTERVAL = Duration.ofSeconds(15);

    private final UserRepository users;

    public PresenceService(UserRepository users) {
        this.users = users;
    }

    /** Прогрев кэша «last seen» из БД при старте: рестарт не обнуляет историю. */
    @PostConstruct
    public void warmUp() {
        try {
            users.loadAllLastSeen().forEach((id, at) -> {
                lastSeen.put(id, at);
                persistedAt.put(id, at);
            });
        } catch (Exception e) {
            // Пустой кэш хуже не сломает: метки просто дозапишутся при активности.
        }
    }

    /** Write-through запись «last seen»: в кэш сразу, в БД с троттлингом (или форсом). */
    private void touchLastSeen(UUID userId, Instant at, boolean force) {
        lastSeen.put(userId, at);
        Instant lastPersist = persistedAt.get(userId);
        Instant now = Instant.now();
        if (!force && lastPersist != null && Duration.between(lastPersist, now).compareTo(PERSIST_INTERVAL) < 0) {
            return;
        }
        persistedAt.put(userId, now);
        try {
            users.updateLastSeen(userId, at);
        } catch (Exception ignored) {
            // Кэш остаётся источником правды до следующей попытки.
        }
    }

    /** Ставит ручной статус; "online" или null снимает его. until == null — пока пользователь не сменит. */
    public void setManualStatus(UUID userId, String status, Instant until) {
        if (status == null || status.isBlank() || "online".equals(status)) {
            if (manualStatuses.remove(userId) != null) {
                // Вернулся из невидимости — отсчёт «last seen» начинается заново.
                touchLastSeen(userId, Instant.now(), true);
            }
            return;
        }
        ManualStatus manual = new ManualStatus(status, until, Instant.now());
        manualStatuses.put(userId, manual);
        // Невидимость — как выход из сети: «last seen» замирает на моменте включения.
        if ("invisible".equals(status)) {
            touchLastSeen(userId, manual.since(), true);
        }
    }

    /** Действующий статус: online / idle / dnd / invisible / offline. Истёкшие снимаются лениво. */
    public String effectiveStatus(UUID userId) {
        ManualStatus manual = validManualStatus(userId);
        if (manual != null) {
            return manual.status();
        }
        return isOnline(userId) ? "online" : "offline";
    }

    /** Срок текущего ручного статуса, null если статус автоматический или "до смены". */
    public Instant manualStatusUntil(UUID userId) {
        ManualStatus manual = validManualStatus(userId);
        return manual == null ? null : manual.until();
    }

    /** Убирает истекшие ручные статусы; возвращает id тех, чей статус изменился. */
    public List<UUID> sweepExpired() {
        Instant now = Instant.now();
        List<UUID> changed = new ArrayList<>();
        for (Map.Entry<UUID, ManualStatus> entry : manualStatuses.entrySet()) {
            if (entry.getValue().until() != null && !entry.getValue().until().isAfter(now)
                    && manualStatuses.remove(entry.getKey(), entry.getValue())) {
                changed.add(entry.getKey());
            }
        }
        changed.addAll(sweepPresenceFlips());
        return changed;
    }

    /**
     * Последний разосланный пирам статус — чтобы свипер сообщал только о
     * переходах (например, истёкший heartbeat после обрыва сети), а не
     * перечислял всех подряд каждые 15 секунд.
     */
    private final ConcurrentHashMap<UUID, String> lastEffective = new ConcurrentHashMap<>();

    private List<UUID> sweepPresenceFlips() {
        List<UUID> changed = new ArrayList<>();
        Set<UUID> watched = new java.util.HashSet<>(socketOnline);
        watched.addAll(heartbeatUntil.keySet());
        watched.addAll(lastEffective.keySet());
        for (UUID id : watched) {
            String status = effectiveStatus(id);
            String prev = lastEffective.put(id, status);
            if (prev != null && !status.equals(prev)) {
                changed.add(id);
            }
        }
        return changed;
    }

    /** True если зритель сам сидит невидимкой — чужие статусы ему не показываем. */
    public boolean hidesPresence(UUID viewerId) {
        return "invisible".equals(effectiveStatus(viewerId));
    }

    /**
     * Честный «last seen» с точки зрения зрителя. Пока зритель невидимка, чужой
     * lastSeen заморожен на моменте включения невидимости: никто не «светится»
     * свежее, чем зритель сам ушёл в тень.
     */
    public Instant lastSeenFor(UUID viewerId, UUID targetId) {
        Instant real = lastSeen.get(targetId);
        if (real == null) {
            return null;
        }
        ManualStatus viewer = validManualStatus(viewerId);
        if (viewer != null && "invisible".equals(viewer.status()) && viewer.since().isBefore(real)) {
            return viewer.since();
        }
        return real;
    }

    /** Обновлять ли «last seen» при активности: невидимка не светится свежим визитом. */
    private boolean tracksLastSeen(UUID userId) {
        ManualStatus manual = validManualStatus(userId);
        return manual == null || !"invisible".equals(manual.status());
    }

    private ManualStatus validManualStatus(UUID userId) {
        ManualStatus manual = manualStatuses.get(userId);
        if (manual == null) {
            return null;
        }
        if (manual.expired(Instant.now())) {
            manualStatuses.remove(userId, manual);
            return null;
        }
        return manual;
    }

    public void setSocketOnline(UUID userId) {
        socketOnline.add(userId);
        if (tracksLastSeen(userId)) {
            touchLastSeen(userId, Instant.now(), false);
        }
    }

    public void markOffline(UUID userId) {
        socketOnline.remove(userId);
        heartbeatUntil.remove(userId);
        if (tracksLastSeen(userId)) {
            touchLastSeen(userId, Instant.now(), true);
        }
    }

    public void heartbeat(UUID userId) {
        if (tracksLastSeen(userId)) {
            touchLastSeen(userId, Instant.now(), false);
        }
        heartbeatUntil.put(userId, Instant.now().plus(HEARTBEAT_TTL));
    }

    public void setTyping(UUID chatId, UUID userId) {
        heartbeat(userId);
        typing.computeIfAbsent(chatId, ignored -> new ConcurrentHashMap<>())
                .put(userId, Instant.now().plus(TYPING_TTL));
    }

    /** Клиент явно сообщил, что печатать перестал — гасим индикатор сразу. */
    public void clearTyping(UUID chatId, UUID userId) {
        ConcurrentHashMap<UUID, Instant> byUser = typing.get(chatId);
        if (byUser != null) {
            byUser.remove(userId);
        }
    }

    public boolean isOnline(UUID userId) {
        ManualStatus manual = validManualStatus(userId);
        // Невидимка выглядит офлайн для всех, даже с живым сокетом.
        if (manual != null && "invisible".equals(manual.status())) {
            return false;
        }
        // Сокет без свежего heartbeat — «зомби»: обрыв сети не закрыл сессию,
        // но клиент уже недоступен (и звонок до него не дойдёт). Честный
        // «в сети» = живой сокет И свежий heartbeat.
        Instant until = heartbeatUntil.get(userId);
        return socketOnline.contains(userId) && until != null && until.isAfter(Instant.now());
    }

    public Instant lastSeenAt(UUID userId) {
        return lastSeen.get(userId);
    }

    /** Печатает ли собеседник (не я) именно в этом чате. */
    public boolean peerTyping(UUID chatId, UUID me) {
        ConcurrentHashMap<UUID, Instant> byUser = typing.get(chatId);
        if (byUser == null || byUser.isEmpty()) {
            return false;
        }
        Instant now = Instant.now();
        for (Map.Entry<UUID, Instant> entry : byUser.entrySet()) {
            if (entry.getKey().equals(me)) {
                continue;
            }
            if (entry.getValue().isAfter(now)) {
                return true;
            }
        }
        return false;
    }
}
