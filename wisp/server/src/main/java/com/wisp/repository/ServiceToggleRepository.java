package com.wisp.repository;

import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Repository;

import java.util.LinkedHashMap;
import java.util.Map;

@Repository
public class ServiceToggleRepository {

    private final JdbcTemplate jdbc;

    public ServiceToggleRepository(JdbcTemplate jdbc) {
        this.jdbc = jdbc;
    }

    public Map<String, Boolean> findAll() {
        return jdbc.query("SELECT service, enabled FROM service_toggles", rs -> {
            Map<String, Boolean> result = new LinkedHashMap<>();
            while (rs.next()) {
                result.put(rs.getString("service"), rs.getInt("enabled") != 0);
            }
            return result;
        });
    }

    public Boolean findEnabled(String service) {
        try {
            Integer value = jdbc.queryForObject(
                    "SELECT enabled FROM service_toggles WHERE service = ?",
                    Integer.class, service);
            return value != null && value != 0;
        } catch (org.springframework.dao.EmptyResultDataAccessException e) {
            return null;
        }
    }

    public void setEnabled(String service, boolean enabled) {
        jdbc.update("""
                        INSERT INTO service_toggles (service, enabled, updated_at) VALUES (?, ?, ?)
                        ON CONFLICT(service) DO UPDATE SET
                            enabled = excluded.enabled,
                            updated_at = excluded.updated_at
                        """,
                service, enabled ? 1 : 0, System.currentTimeMillis());
    }
}
