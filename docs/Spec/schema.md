# WEN Audio Platform 1.1 — 数据库 Schema 规范

> Schema 版本：2（`SchemaStatements.CurrentSchemaVersion`）｜ 引擎：SQLite（WAL 模式）
> 实现：`src/WEN.Audio.Storage/SchemaStatements.cs`、`PlatformDatabase.cs`、`MigrationRunner`
> v2 迁移：`application-registration-document-v1`（`applications.document`，保存通用域/能力声明/协议版本）

## 1. 存储布局

```
<data-dir>/
  platform.db           主库（WAL：platform.db-wal / platform.db-shm 为运行时附属）
  backup/
    platform-yyyyMMdd-HHmmss.db   备份（SQLite backup API，WAL 安全）
```

PRAGMA（每次连接建立时应用，`PlatformDatabase.ApplyPragmas`）：
`journal_mode=WAL`、`synchronous=NORMAL`、`foreign_keys=ON`、`busy_timeout=5000`。

**并发模型**（ADR-005）：单写入者（Host）串行化所有写操作（`WriteAsync` 闸门 + 事务）；
多读者通过独立连接并发读（WAL 不阻塞读者）。

## 2. 表清单（v1，10 表）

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

## 3. 迁移规则（ADR-010）

1. 迁移以 `IMigration` 实现，版本号单调递增；`schema_migrations` 记录已应用版本（幂等）。
2. **失败必须回滚**：迁移在事务内执行，异常整体回滚、版本不推进、不残留半张表
   （Recovery 测试：`FailingMigration` 注入验证）。
3. 可重复执行：`InitializeAsync` 多次调用安全（迁移二次运行 no-op，Migration 测试验证）。
4. **向后兼容窗口**：v1→v2 迁移期间旧行必须仍可读（只加列/加表，不删改语义）。
5. 三层版本号分离：Protocol / Event-Schema / Db-Schema（见 ADR-010）。

## 4. 与 Cleaner 库的关系（宪法 1.5：互不破坏）

- Platform 库是**独立新库**（platform.db），不写入、不修改 Cleaner 库文件。
- Cleaner 侧只增列/映射表（见施工单），不动现有 3 表 7 索引语义。
- 双向同步只走事件协议，**禁止直接互写数据库文件**。

## 5. 备份与恢复

- `BackupAsync`：SQLite backup API（WAL 安全），输出到 `<data-dir>/backup/platform-<ts>.db`。
- 恢复：停机→替换 platform.db→启动（迁移器自动补版本）。
- 验证：备份文件以只读连接打开，表数 ≥10（Migration 测试验证）。
