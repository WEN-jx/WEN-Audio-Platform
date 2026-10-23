# ADR-010：版本与迁移策略（三版本号 + 可回滚迁移）

**状态：** 已接受（2026-10-12）
**决策类型：** 兼容性/迁移

## 问题
协议、契约、数据库 Schema 三个层面如何版本化？旧应用仍在运行时如何安全升级？

## 决定
**三层版本号，独立演进：**
1. **ProtocolVersion（协议版本）**：JSON-RPC 方法集 + 帧格式 + 管道名的兼容面。格式 `MAJOR.MINOR`。MAJOR 变 = 不兼容（新管道名并行监听，旧版应用继续用旧 Host 或拒绝升级提示）；MINOR 变 = 纯增方法/字段，向后兼容。
2. **SchemaVersion（契约版本）**：每个 JSON Schema 独立 `$id` + 版本；事件/任务 Payload 内嵌 `schemaVersion`，消费者按版本解析（未知字段保留不删）。
3. **DbSchemaVersion（数据库版本）**：SQLite `user_version` + `schema_migrations` 表；每个迁移是一个具名、有序、可测试的步骤；**迁移前自动备份**（`Backups/schema-vN-<ts>.db`），失败回滚备份。

**升级规则：**
- 客户端启动必调 `GetPlatformInfo` → 比对兼容矩阵（见 docs/Compatibility）→ 不兼容**明确报错退出**，不允许静默降级。
- 旧应用运行中升级 Host：平台检测到旧客户端仍持有旧协议连接 → Host 拒绝执行迁移，等待旧客户端退出（或用户选择强制迁移并提示旧客户端将失效）。
- 事件 Payload 只增不删；新字段消费者必须能安全忽略旧事件中的缺失字段。
- **禁止静默丢弃未知字段**：存储层对未知顶层字段保留原文（`Extensions` JSON 列）。
