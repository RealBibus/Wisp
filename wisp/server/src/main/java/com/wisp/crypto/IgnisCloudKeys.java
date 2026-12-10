package com.wisp.crypto;

import org.springframework.stereotype.Component;

import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Реестр REST-ключей Ignis Cloud: sid WS-сессии → ключ из Noise-хендшейка.
 * Ключ регистрируется на noise.fin и удаляется при закрытии WS-сессии.
 */
@Component
public class IgnisCloudKeys {

    private final Map<String, byte[]> keys = new ConcurrentHashMap<>();

    public void register(String sid, byte[] restKey) {
        keys.put(sid, restKey.clone());
    }

    /** Ключ сессии или null, если WS-сессия не установила Noise-канал. */
    public byte[] get(String sid) {
        byte[] key = keys.get(sid);
        return key == null ? null : key.clone();
    }

    public void unregister(String sid) {
        keys.remove(sid);
    }
}
