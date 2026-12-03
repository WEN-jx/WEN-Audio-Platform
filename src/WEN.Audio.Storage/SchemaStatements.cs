using System.Text;
using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>Schema DDL（v1）。v3 起新增的表见 <see cref="AssetFileMapTables"/>。</summary>
public static class SchemaStatements
{
    public const int CurrentSchemaVersion = 5;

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

    /// <summary>
    /// v3（ADR-012 / ADR-013）：公共文件身份映射 + 事件投递失败记录。
    /// asset_file_map 是映射表，不是"公共 files 表"——它不复制应用的文件清单，
    /// 只保存 Platform 侧分配的身份（FileId / LocationId）与资产、路径的对应关系。
    /// 应用现有数据库表结构一律不动。
    /// </summary>
    public static readonly string[] AssetFileMapTables =
    [
        """
        CREATE TABLE IF NOT EXISTS asset_file_map (
            location_id  TEXT    PRIMARY KEY,
            file_id      TEXT    NOT NULL,
            asset_id     TEXT    NOT NULL,
            path         TEXT    NOT NULL COLLATE NOCASE,
            state        INTEGER NOT NULL,
            content_hash TEXT    NULL,
            file_size    INTEGER NULL,
            created_at   TEXT    NOT NULL,
            updated_at   TEXT    NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_afm_file ON asset_file_map(file_id);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_afm_asset ON asset_file_map(asset_id);
        """,
        // 同一条路径在同一时刻只能有一个"当前绑定"，历史行不受限。
        """
        CREATE UNIQUE INDEX IF NOT EXISTS ux_afm_active_path
            ON asset_file_map(path) WHERE state = 0;
        """,
        """
        CREATE TABLE IF NOT EXISTS event_delivery_failures (
            event_id        TEXT    NOT NULL,
            application_id  TEXT    NOT NULL,
            attempts        INTEGER NOT NULL,
            last_error      TEXT    NOT NULL,
            first_failed_at TEXT    NOT NULL,
            last_failed_at  TEXT    NOT NULL,
            PRIMARY KEY (event_id, application_id)
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_edf_app ON event_delivery_failures(application_id);
        """,
    ];

    /// <summary>
    /// v4（ADR-015）：本机能力说明书。tools 是主表，locations / capabilities 是它的两张子表，
    /// verifications 保留每次验证的证据，discovery_runs 记录每轮扫描的账。
    ///
    /// 设计取舍：主表同时保留"可查询列"与完整 document JSON。
    /// 列用于筛选（kind/state/level），document 用于原样还原说明书，
    /// 避免列一多就写不进去，也避免只存 JSON 导致全表扫描。
    /// </summary>
    public static readonly string[] CapabilityCatalogTables =
    [
        """
        CREATE TABLE IF NOT EXISTS tools (
            tool_id           TEXT    PRIMARY KEY,
            kind              INTEGER NOT NULL,
            name              TEXT    NOT NULL,
            version           TEXT    NULL,
            vendor            TEXT    NULL,
            install_path      TEXT    NULL,
            executable_path   TEXT    NULL,
            state             INTEGER NOT NULL,
            level             INTEGER NOT NULL,
            risk              INTEGER NOT NULL,
            content_signature TEXT    NULL,
            first_seen_at     TEXT    NOT NULL,
            last_seen_at      TEXT    NOT NULL,
            last_verified_at  TEXT    NULL,
            document          TEXT    NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tools_kind ON tools(kind);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tools_state ON tools(state);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tools_name ON tools(name COLLATE NOCASE);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tools_vendor ON tools(vendor COLLATE NOCASE);
        """,
        """
        CREATE TABLE IF NOT EXISTS tool_locations (
            tool_id      TEXT    NOT NULL,
            path         TEXT    NOT NULL COLLATE NOCASE,
            form         TEXT    NOT NULL,
            exists_flag  INTEGER NOT NULL,
            size_bytes   INTEGER NULL,
            source       TEXT    NULL,
            last_seen_at TEXT    NULL,
            PRIMARY KEY (tool_id, path)
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tool_loc_path ON tool_locations(path);
        """,
        """
        CREATE TABLE IF NOT EXISTS tool_capabilities (
            tool_id       TEXT    NOT NULL,
            capability_id TEXT    NOT NULL,
            name          TEXT    NOT NULL,
            invocation    INTEGER NOT NULL,
            level         INTEGER NOT NULL,
            risk          INTEGER NOT NULL,
            PRIMARY KEY (tool_id, capability_id)
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tool_cap_invocation ON tool_capabilities(invocation);
        """,
        """
        CREATE TABLE IF NOT EXISTS tool_verifications (
            verification_id INTEGER PRIMARY KEY AUTOINCREMENT,
            tool_id         TEXT    NOT NULL,
            verified_at     TEXT    NOT NULL,
            level           INTEGER NOT NULL,
            note            TEXT    NOT NULL,
            evidence        TEXT    NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_tool_ver_tool ON tool_verifications(tool_id);
        """,
        """
        CREATE TABLE IF NOT EXISTS discovery_runs (
            run_id       TEXT PRIMARY KEY,
            started_at   TEXT NOT NULL,
            completed_at TEXT NOT NULL,
            total_found  INTEGER NOT NULL,
            added        INTEGER NOT NULL,
            updated      INTEGER NOT NULL,
            unchanged    INTEGER NOT NULL,
            missing      INTEGER NOT NULL,
            elapsed_ms   INTEGER NOT NULL,
            errors       TEXT NULL,
            document     TEXT NOT NULL
        );
        """,
    ];

    /// <summary>
    /// v5（ADR-016）：增量扫描、扫描历史、音源库根目录、插件探测上报。
    ///
    /// 分表而不是塞进 tools：这些数据的生命周期完全不同——
    /// scan_state 每轮覆盖、discovery_changes 只增、library_roots 是用户配置、
    /// plugin_probe_reports 是外部产品上报的原始证据（保留原样，便于追责与重放）。
    /// </summary>
    public static readonly string[] IncrementalScanTables =
    [
        """
        CREATE TABLE IF NOT EXISTS library_roots (
            path             TEXT PRIMARY KEY COLLATE NOCASE,
            label            TEXT NULL,
            source           TEXT NOT NULL,
            added_at         TEXT NOT NULL,
            is_available     INTEGER NOT NULL,
            discovered_count INTEGER NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS scan_state (
            scope           TEXT PRIMARY KEY,
            signature       TEXT NOT NULL,
            last_scanned_at TEXT NOT NULL,
            record_count    INTEGER NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS discovery_changes (
            change_id INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id    TEXT    NOT NULL,
            tool_id   TEXT    NOT NULL,
            tool_name TEXT    NOT NULL,
            kind      INTEGER NOT NULL,
            changed_at TEXT   NOT NULL,
            detail    TEXT    NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_changes_run ON discovery_changes(run_id);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_changes_tool ON discovery_changes(tool_id);
        """,
        """
        CREATE TABLE IF NOT EXISTS plugin_probe_reports (
            report_id        INTEGER PRIMARY KEY AUTOINCREMENT,
            tool_id          TEXT    NULL,
            cid              TEXT    NULL,
            reported_by      TEXT    NOT NULL,
            load_outcome     INTEGER NOT NULL,
            parameters_read  INTEGER NULL,
            parameters_write INTEGER NULL,
            audio_processed  INTEGER NULL,
            automation       INTEGER NULL,
            notes            TEXT    NULL,
            reported_at      TEXT    NOT NULL
        );
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_probe_tool ON plugin_probe_reports(tool_id);
        """,
        """
        CREATE INDEX IF NOT EXISTS ix_probe_cid ON plugin_probe_reports(cid);
        """,
    ];
}
