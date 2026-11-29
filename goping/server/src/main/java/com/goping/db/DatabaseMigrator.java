package com.goping.db;

import com.goping.config.AppProperties;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.beans.factory.InitializingBean;
import org.springframework.core.io.ByteArrayResource;
import org.springframework.core.io.Resource;
import org.springframework.core.io.support.EncodedResource;
import org.springframework.core.io.support.PathMatchingResourcePatternResolver;
import org.springframework.jdbc.datasource.init.ScriptUtils;
import org.springframework.stereotype.Component;

import javax.sql.DataSource;
import java.nio.charset.StandardCharsets;
import java.sql.Connection;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.util.Arrays;
import java.util.Comparator;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Simple SQLite migrator: classpath:db/migration/*.sql in numeric version
 * order. Applied versions are stored in schema_migrations. Migrations run
 * before the web server accepts connections, and ALTER TABLE statements are
 * skipped when the column already exists.
 */
@Component
public class DatabaseMigrator implements InitializingBean {

    private static final Logger log = LoggerFactory.getLogger(DatabaseMigrator.class);
    private static final Pattern VERSION = Pattern.compile("^V(\\d+)__");
    private static final Pattern ADD_COLUMN = Pattern.compile(
            "^\\s*ALTER\\s+TABLE\\s+(\\w+)\\s+ADD\\s+COLUMN\\s+(\\w+)",
            Pattern.CASE_INSENSITIVE);

    private final DataSource dataSource;
    private final AppProperties properties;

    public DatabaseMigrator(DataSource dataSource, AppProperties properties) {
        this.dataSource = dataSource;
        this.properties = properties;
    }

    @Override
    public void afterPropertiesSet() throws Exception {
        migrate();
    }

    private void migrate() throws Exception {
        try (Connection connection = dataSource.getConnection()) {
            try (PreparedStatement statement = connection.prepareStatement("""
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version    TEXT PRIMARY KEY,
                        applied_at INTEGER NOT NULL
                    )
                    """)) {
                statement.execute();
            }

            if (!properties.autoMigrate()) {
                log.info("Auto-migration disabled, skipping SQL migrations");
                return;
            }

            Resource[] resources = new PathMatchingResourcePatternResolver()
                    .getResources("classpath:db/migration/*.sql");
            // V10 must not be sorted before V2.
            Arrays.sort(resources, Comparator.comparingInt(DatabaseMigrator::versionNumber));

            for (Resource resource : resources) {
                String version = resource.getFilename();
                if (version == null || isApplied(connection, version)) {
                    continue;
                }
                apply(connection, resource, version);
                log.info("Applied migration {}", version);
            }
        }
    }

    private static int versionNumber(Resource resource) {
        String name = resource.getFilename();
        if (name == null) return Integer.MAX_VALUE;
        Matcher matcher = VERSION.matcher(name);
        return matcher.find() ? Integer.parseInt(matcher.group(1)) : Integer.MAX_VALUE;
    }

    private boolean isApplied(Connection connection, String version) throws Exception {
        try (PreparedStatement statement = connection.prepareStatement(
                "SELECT 1 FROM schema_migrations WHERE version = ?")) {
            statement.setString(1, version);
            try (ResultSet resultSet = statement.executeQuery()) {
                return resultSet.next();
            }
        }
    }

    private void apply(Connection connection, Resource resource, String version) throws Exception {
        String sql = new String(resource.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
        sql = skipExistingColumns(connection, sql);
        boolean previousAutoCommit = connection.getAutoCommit();
        connection.setAutoCommit(false);
        try {
            ScriptUtils.executeSqlScript(connection,
                    new EncodedResource(new ByteArrayResource(sql.getBytes(StandardCharsets.UTF_8)),
                            StandardCharsets.UTF_8));
            try (PreparedStatement statement = connection.prepareStatement(
                    "INSERT INTO schema_migrations (version, applied_at) VALUES (?, ?)")) {
                statement.setString(1, version);
                statement.setLong(2, System.currentTimeMillis());
                statement.executeUpdate();
            }
            connection.commit();
        } catch (Exception e) {
            connection.rollback();
            throw new IllegalStateException("Failed to apply migration " + version, e);
        } finally {
            connection.setAutoCommit(previousAutoCommit);
        }
    }

    private String skipExistingColumns(Connection connection, String sql) throws Exception {
        StringBuilder result = new StringBuilder();
        for (String line : sql.split("\\R", -1)) {
            Matcher matcher = ADD_COLUMN.matcher(line);
            if (matcher.find() && columnExists(connection, matcher.group(1), matcher.group(2))) {
                result.append("-- skipped already existing column ")
                        .append(matcher.group(2).toLowerCase(Locale.ROOT))
                        .append('\n');
            } else {
                result.append(line).append('\n');
            }
        }
        return result.toString();
    }

    private boolean columnExists(Connection connection, String table, String column) throws Exception {
        // Only called with identifiers read from our own migration scripts.
        try (PreparedStatement statement = connection.prepareStatement(
                "PRAGMA table_info(" + table + ")");
             ResultSet resultSet = statement.executeQuery()) {
            while (resultSet.next()) {
                if (column.equalsIgnoreCase(resultSet.getString("name"))) return true;
            }
        }
        return false;
    }
}
