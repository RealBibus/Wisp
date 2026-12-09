package com.goping.realtime;

import com.goping.service.PresenceService;
import jakarta.annotation.PreDestroy;
import org.springframework.stereotype.Component;

import java.util.UUID;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;

/**
 * Каждые 15 секунд снимает истекшие ручные статусы (idle/dnd/invisible) и
 * рассылает пирам обновление присенса. Пользователю не обязательно быть
 * онлайн — возврат статуса происходит на сервере.
 */
@Component
public class StatusSweeper {

    private final PresenceService presence;
    private final RealtimeEvents events;
    private final ScheduledExecutorService executor = Executors.newSingleThreadScheduledExecutor(r -> {
        Thread thread = new Thread(r, "status-sweeper");
        thread.setDaemon(true);
        return thread;
    });

    public StatusSweeper(PresenceService presence, RealtimeEvents events) {
        this.presence = presence;
        this.events = events;
        executor.scheduleWithFixedDelay(this::sweep, 15, 15, TimeUnit.SECONDS);
    }

    private void sweep() {
        try {
            for (UUID userId : presence.sweepExpired()) {
                events.presenceChanged(userId);
            }
        } catch (Exception e) {
            // Фон-задача не должна умирать из-за разовой ошибки.
        }
    }

    @PreDestroy
    public void shutdown() {
        executor.shutdownNow();
    }
}
