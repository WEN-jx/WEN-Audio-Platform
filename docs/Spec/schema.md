# WEN Audio Platform 1.2 — 数据库 Schema 规范

> Schema 版本：3（`SchemaStatements.CurrentSchemaVersion`）｜ 引擎：SQLite（WAL 模式）
> 实现：`src/WEN.Audio.Storage/SchemaStatements.cs`、`PlatformDatabase.cs`、`MigrationRunner`
> v2 迁移：`application-registration-document-v1`（`applications.document`，保存通用域/能力声明/协议版本）
> v3 迁移：`asset-file-map-and-delivery-tracking-v1`（`asset_file_map`、`event_delivery_failures`，ADR-012/014）

## 1. 存储布局

```
<data-dir>/
  platform.db                                    主库（WAL：-wal / -shm 为运行时附属）
  backups/
    platform-yyyyMMdd-HHmmss.db                  手动/例行备份（SQLite backup API，WAL 安全）
    platform-pre-v<N>-yyyyMMdd-HHmmss.db         迁移前自动备份（ADR-013，保留最近 3 份）
```

PRAGMA（每次连接建立时应用，`PlatformDatabase.ApplyPragmas`）：
`journal_mode=WAL`、`synchronous=NORMAL`、`foreign_keys=ON`、`busy_timeout=5000`。

**并发模型**（ADR-005）：单写入者（Host）串行化所有写操作（`WriteAsync` 闸门 + 事务）；
多读者通过独立连接并发读（WAL 不阻塞读者）。

## 2. 表清单（v5，21 表）

v1 建 10 表；v2 给 `applications` 加 `document` 列；v3 新增 `asset_file_map` 与 `event_delivery_failures`。

### 2.1 schema_migrations — 迁移记录

| 列 | 类型 | 说明 |
|----|------|------|
| id | INTEGER PK AUTOINCREMENT | |
| version | INTEGER NOT NULL UNIQUE | 迁移版本 |
| name | TEXT NOT NULL | 迁移名 |
| applied_at | TEXT NOT NULL | ISO-8601 |

### 2.2 assets — 资产主表（投影 + document）

| 列 | 类型 | 说明 |
|----|------|------|
| asset_id | TEXT PK | AssetId（UUIDv7 字符串） |
| state | TEXT NOT NULL | AssetState 枚举名 |
| content_hash | TEXT NULL | SHA-256 hex（未计算为 NULL） |
| hash_status | INTEGER NOT NULL | 0-3 |
| primary_path | TEXT NULL | 主位置路径（索引列） |
| file_name | TEXT NULL | 主文件名（索引列） |
| created_at / updated_at | TEXT NOT NULL | ISO-8601 |
| document | TEXT NOT NULL | **完整 Asset JSON**（权威） |

索引：`ix_assets_state`、`ix_assets_hash`、`ix_assets_file_name`。
> 索引列是查询加速的投影；权威数据在 `document`。未知字段随 document 原文保留（ADR-010）。

### 2.3 asset_locations — 资产位置

| 列 | 类型 | 说明 |
|----|------|------|
| asset_id | TEXT NOT NULL | → assets.asset_id |
| path | TEXT NOT NULL COLLATE NOCASE | Windows 路径大小写不敏感 |
| state | INTEGER NOT NULL | LocationState |
| volume_id | TEXT NULL | 卷标识（离线盘判定） |
| is_primary | INTEGER NOT NULL | 0/1 |
| PK | (asset_id, path) | 同资产同路径唯一 |

索引：`ix_locations_path`（路径→资产反查，重命名后身份找回的关键）。

### 2.4 asset_relationships — 资产关系

`relationship_id` TEXT PK、`from_asset_id`、`to_asset_id`、`kind` INTEGER、`task_id` NULL、
`created_at`。索引：`ix_rel_from`、`ix_rel_to`。

### 2.5 events — 事件溯源事实源（只追加）

| 列 | 类型 | 说明 |
|----|------|------|
| sequence | INTEGER PK AUTOINCREMENT | 全局单调序号（Host 分配） |
| event_id | TEXT NOT NULL UNIQUE | 事件 ID |
| type | TEXT NOT NULL | EventType 枚举名 |
| schema_version | TEXT NOT NULL | payload schema 版本 |
| source_app | TEXT NOT NULL | 来源应用 |
| asset_id / content_id / operation_id / task_id | TEXT NULL | 关联 |
| occurred_at | TEXT NOT NULL | 生产者时钟 |
| payload | TEXT NOT NULL | payload JSON |
| correlation_id / causation_id | TEXT NULL | LoopGuard / 对账 |
| idempotency_key | TEXT NOT NULL | 幂等 |
| document | TEXT NOT NULL | 完整信封 JSON |

索引：`ix_events_asset`、`ix_events_type`。

### 2.6 idempotency_keys — 幂等键

`key` TEXT PK、`kind` TEXT NOT NULL、`created_at`、`result` TEXT NULL（首次结果缓存）。

### 2.7 consumer_cursors — 消费者游标

`application_id` TEXT PK、`sequence` INTEGER NOT NULL（已 ACK 到的序号）、`updated_at`。
补拉语义：`events WHERE sequence > cursor ORDER BY sequence`。

### 2.8 tasks — 任务

`task_id` TEXT PK、`type` INTEGER、`source_app`、`target_app`、`status` INTEGER、
`created_at`、`updated_at`、`completed_at` NULL、`document` TEXT NOT NULL（完整 TaskRecord）。
索引：`ix_tasks_target(target_app, status)`（ListPendingTasks 热路径）。

### 2.9 applications — 应用注册表

`application_id` TEXT PK、`display_name`、`version`、`kind` INTEGER、
`capabilities` TEXT（JSON 数组，v1.0 兼容列）、`registered_at`、`last_seen`、
`document` TEXT NULL（v2：完整 ApplicationRegistration 文档，含 protocolVersion / domains / capabilityDeclarations）；
旧行 `document` 为 NULL 时回退读取 `capabilities` 列，不丢历史注册数据。

### 2.10 operations — 操作记录

`operation_id` TEXT PK、`type` INTEGER、`source_app`、`status` INTEGER、
`started_at`、`completed_at` NULL、`task_id` NULL、`batch_id` NULL、`document` TEXT。

### 2.11 asset_file_map — 资产/文件/位置映射（v3，ADR-012）

| 列 | 类型 | 说明 |
|----|------|------|
| location_id | TEXT PK | LocationId（一次"某文件在某路径"的事实） |
| file_id | TEXT NOT NULL | FileId（同一文件多行共用；移动/重命名不变） |
| asset_id | TEXT NOT NULL | 所属资产（一个资产可有多个文件） |
| path | TEXT NOT NULL COLLATE NOCASE | 物理路径（定位用，**不是身份**） |
| state | INTEGER NOT NULL | AssetFileState：0 Active / 1 Missing / 2 Superseded / 3 OfflineVolume |
| content_hash | TEXT NULL | 字节级 SHA-256 线索 |
| file_size | INTEGER NULL | 最近一次已知大小 |
| created_at / updated_at | TEXT NOT NULL | ISO-8601 |

索引：`ix_afm_file`、`ix_afm_asset`，
以及部分唯一索引 `ux_afm_active_path ON asset_file_map(path) WHERE state = 0`
（同一路径同一时刻只能有一条"当前绑定"，历史行不受限）。

> 它是**映射表**，不是公共 files 表：不复制应用的文件清单，不接管归属，不改应用现有表结构。

### 2.12 event_delivery_failures — 投递失败记录（v3，ADR-014）

`event_id` TEXT、`application_id` TEXT、`attempts` INTEGER、`last_error` TEXT、
`first_failed_at`、`last_failed_at`，主键 `(event_id, application_id)`，索引 `ix_edf_app`。

> 事件本体仍在 `events` 日志中；这里只记"这个应用没收到"，投递成功后该行被删除。

### 2.13 tools — 能力说明书主表（v4，ADR-015）

`tool_id` TEXT PK、`kind` INTEGER、`name` TEXT、`version`、`vendor`、`install_path`、`executable_path`、
`state` INTEGER、`level` INTEGER、`risk` INTEGER、`content_signature`、`first_seen_at`、`last_seen_at`、
`last_verified_at`、`document` TEXT。

索引：`ix_tools_kind`、`ix_tools_state`、`ix_tools_name`（NOCASE）、`ix_tools_vendor`（NOCASE）。

> 同时保留可查询列与完整 `document`：列用于筛选，JSON 用于原样还原说明书。
> 只存 JSON 会全表扫描，只存列则字段一多就写不进去。

### 2.14 tool_locations — 安装位置（v4）

`tool_id`、`path`（NOCASE）、`form`（bundle/dll/exe/directory/file/registry）、`exists_flag`、
`size_bytes`、`source`、`last_seen_at`，主键 `(tool_id, path)`，索引 `ix_tool_loc_path`。

> 一个工具可有多份拷贝（同款插件装在两处）：合并成一条记录、多个位置。
> 每次扫描**整体替换**该工具的位置集合，不做增量合并。

### 2.15 tool_capabilities — 能力清单（v4）

`tool_id`、`capability_id`、`name`、`invocation` INTEGER、`level` INTEGER、`risk` INTEGER，
主键 `(tool_id, capability_id)`，索引 `ix_tool_cap_invocation`。

> 能力与工具分开存，是因为同一个工具内部等级不一致是正常的：
> "存在性"已验证，"音频处理"未验证——压成一个等级就是虚报。

### 2.16 tool_verifications — 验证历史（v4）

`verification_id` INTEGER PK AUTOINCREMENT、`tool_id`、`verified_at`、`level`、`note`、`evidence`，
索引 `ix_tool_ver_tool`。

> **追加式**：每次验证都留一行，不覆盖。等级变化必须有据可查。

### 2.17 discovery_runs — 扫描账目（v4）

`run_id` TEXT PK、`started_at`、`completed_at`、`total_found`、`added`、`updated`、`unchanged`、
`missing`、`elapsed_ms`、`errors`（JSON 数组）、`document`。

> 记的是"这一轮发生了什么"，用于回答"上次扫描是什么时候、漏了什么"。

### 2.18 library_roots — 音源库根目录（v5）

`path`（PK，NOCASE）、`label`、`source`（user/auto）、`added_at`、`is_available`、`discovered_count`。

> 只存"根在哪里"。库本身仍是 `tools` 里的 `SampleLibrary` / `SampleDirectory` 记录。

### 2.19 scan_state — 增量扫描签名（v5）

`scope`（PK，形如 `vst3@c://program files\common files\vst3`）、`signature`、`last_scanned_at`、`record_count`。

> 每轮覆盖。签名 = 条目数 + 最新写入时间（深度 2–3 层），见 ADR-016。

### 2.20 discovery_changes — 逐条变化（v5）

`change_id` PK AUTOINCREMENT、`run_id`、`tool_id`、`tool_name`、`kind`、`changed_at`、`detail`；
索引 `ix_changes_run`、`ix_changes_tool`。

> **只增不覆盖**：`Updated` 与 `Moved` 分开记，`Restored` 不计入 `Added`。

### 2.21 plugin_probe_reports — 插件探测上报（v5）

`report_id` PK、`tool_id`、`cid`、`reported_by`、`load_outcome`、`parameters_read`、
`parameters_write`、`audio_processed`、`automation`、`notes`、`reported_at`；
索引 `ix_probe_tool`、`ix_probe_cid`。

> 原始证据保留每一次，便于追责与重放；能力等级由 `tools` 的投影列反映。

## 3. 迁移规则（ADR-010 / ADR-013）

1. 迁移以 `IMigration` 实现，版本号单调递增；`schema_migrations` 记录已应用版本（幂等）。
2. **迁移前必须备份**（v1.2 起）：存在待应用迁移且库已有历史时，先用 SQLite backup API 落备份，
   通过 `integrity_check` 与 `schema_migrations` 行数校验后才允许继续；备份失败即中止迁移。
   全新库不备份（无可丢失数据）。
3. **失败必须回滚**：迁移在事务内执行，异常整体回滚、版本不推进、不残留半张表，
   并抛 `MigrationFailedException`（携带备份路径）。
4. 可重复执行：`InitializeAsync` 多次调用安全（迁移二次运行 no-op，Migration 测试验证）。
5. **向后兼容窗口**：v1→v2→v3 迁移期间旧行必须仍可读（只加列/加表，不删改语义）。
6. 三层版本号分离：Protocol / Event-Schema / Db-Schema（见 ADR-010）。

## 4. 与 Cleaner 库的关系（宪法 1.5：互不破坏）

- Platform 库是**独立新库**（platform.db），不写入、不修改 Cleaner 库文件。
- Cleaner / Library 侧只允许增列或增映射表（后续阶段实施），不动其现有表与索引语义。
  截至 1.2，**两个应用侧尚未做任何库结构改动**。
- 双向同步只走事件协议，**禁止直接互写数据库文件**。

## 5. 备份与恢复

- `PlatformDatabase.BackupAsync`：SQLite backup API（WAL 安全），输出到 `<data-dir>/backups/platform-<ts>.db`。
- 迁移前自动备份：`platform-pre-v<N>-<ts>.db`，保留最近 3 份（`MigrationBackupPolicy`）。
- 恢复：停机 → 用备份文件覆盖 `platform.db`（并删除残留 `-wal`/`-shm`）→ 启动，迁移器自动对齐版本。
- 验证（`tests/Migration/MigrationBackupTests.cs`）：备份的 `PRAGMA integrity_check` 必须为 `ok`，
  且 `schema_migrations` 行数与原库一致；恢复后版本与数据回到升级前，并可再次正常升级。
