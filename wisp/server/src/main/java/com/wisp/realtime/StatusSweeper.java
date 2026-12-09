package com.wisp.realtime;

import com.wisp.service.PresenceService;
import jakarta.annotation.PreDestroy;
import org.springframework.stereotype.Component;

import java.util.UUID;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;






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

        }
    }

    @PreDestroy
    public void shutdown() {
        executor.shutdownNow();
    }
}
