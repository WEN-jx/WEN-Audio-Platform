using System.Text;
using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>Schema DDL（v1）。</summary>
public static class SchemaStatements
{
    public const int CurrentSchemaVersion = 2;

    public static readonly string[] InitialTables =
    [
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            version    INTEGER NOT NULL UNIQUE,
            name       TEXT    NOT NULL,
            applied_at TEXT    NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS assets (
            asset_id     TEXT PRIMARY KEY,
            state        TEXT    NOT NULL,
            content_hash TEXT    NULL,
            hash_status  INTEGER NOT NULL,
            primary_path TEXT    NULL,
            file_name    TEXT    NULL,
            created_at   TEXT    NOT NULL,
            updated_at   TEXT    NOT NULL,
            document     TEXT    NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_assets_state ON assets(state);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_assets_hash ON assets(content_hash);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_assets_file_name ON assets(file_name);
        """,
        """
        CREATE TABLE IF NOT EXISTS asset_locations (
            asset_id   TEXT    NOT NULL,
            path       TEXT    NOT NULL COLLATE NOCASE,
            state      INTEGER NOT NULL,
            volume_id  TEXT    NULL,
            is_primary INTEGER NOT NULL,
            PRIMARY KEY (asset_id, path)
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_locations_path ON asset_locations(path);
        """,
        """
        CREATE TABLE IF NOT EXISTS asset_relationships (
            relationship_id TEXT PRIMARY KEY,
            from_asset_id   TEXT NOT NULL,
            to_asset_id     TEXT NOT NULL,
            kind            INTEGER NOT NULL,
            task_id         TEXT NULL,
            created_at      TEXT NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_rel_from ON asset_relationships(from_asset_id);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_rel_to ON asset_relationships(to_asset_id);
        """,
        """
        CREATE TABLE IF NOT EXISTS events (
            sequence        INTEGER PRIMARY KEY AUTOINCREMENT,
            event_id        TEXT NOT NULL UNIQUE,
            type            TEXT NOT NULL,
            schema_version  TEXT NOT NULL,
            source_app      TEXT NOT NULL,
            asset_id        TEXT NULL,
            content_id      TEXT NULL,
            operation_id    TEXT NULL,
            task_id         TEXT NULL,
            occurred_at     TEXT NOT NULL,
            payload         TEXT NOT NULL,
            correlation_id  TEXT NULL,
            causation_id    TEXT NULL,
            idempotency_key TEXT NOT NULL,
            document        TEXT NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_events_asset ON events(asset_id);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_events_type ON events(type);
        """,
        """
        CREATE TABLE IF NOT EXISTS idempotency_keys (
            key        TEXT PRIMARY KEY,
            kind       TEXT NOT NULL,
            created_at TEXT NOT NULL,
            result     TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS consumer_cursors (
            application_id TEXT PRIMARY KEY,
            sequence       INTEGER NOT NULL,
            updated_at     TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS tasks (
            task_id       TEXT PRIMARY KEY,
            type          INTEGER NOT NULL,
            source_app    TEXT    NOT NULL,
            target_app    TEXT    NOT NULL,
            status        INTEGER NOT NULL,
            created_at    TEXT    NOT NULL,
            updated_at    TEXT    NOT NULL,
            completed_at  TEXT    NULL,
            document      TEXT    NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tasks_target ON tasks(target_app, status);
        """,
        """
        CREATE TABLE IF NOT EXISTS applications (
            application_id TEXT PRIMARY KEY,
            display_name   TEXT    NOT NULL,
            version        TEXT    NOT NULL,
            kind           INTEGER NOT NULL,
            capabilities   TEXT    NOT NULL,
            registered_at  TEXT    NOT NULL,
            last_seen      TEXT    NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS operations (
            operation_id TEXT PRIMARY KEY,
            type         INTEGER NOT NULL,
            source_app   TEXT    NOT NULL,
            status       INTEGER NOT NULL,
            started_at   TEXT    NOT NULL,
            completed_at TEXT    NULL,
            task_id      TEXT    NULL,
            batch_id     TEXT    NULL,
            document     TEXT    NOT NULL
        );
        """,
    ];
}
