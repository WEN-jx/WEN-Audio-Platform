# ADR-005：存储选型（SQLite + WAL，事件溯源）

**状态：** 已接受（2026-10-12）
**决策类型：** 架构/存储

## 问题
Platform 的本地存储形态？是否让各应用共享同一个数据库？

## 候选方案
- A. 各应用共享一个 SQLite 库文件（直接互访）
- B. Platform 独占 SQLite（WAL），对外只暴露 API/事件；库内含事件日志 + 资产投影表
- C. 纯文件（JSONL 事件日志，无数据库）
- D. 嵌入式服务器（如 LiteDB/RavenDB embedded）

## 评估
- A 被宪法明确否定（不得要求未来所有应用直接操作同一个 SQLite 数据库）：多写入者锁竞争、schema 迁移会波及其他应用、耦合崩溃面。
- B：单写入者（Platform host）串行化所有变更；WAL 支持多读者不阻塞写者；Microsoft.Data.Sqlite 是 Cleaner 已用依赖，团队有运维经验；查询能力强（资产检索/任务查询）；迁移器可管理 user_version。
- C：无事务、无复杂查询、十万级资产检索不可行。
- D：新依赖、新概念、迁移工具链弱。

## 决定
**选 B。结构：**
- `events` 表：持久化事件日志（Sequence 单调递增主键）——**系统事实来源**。
- 资产/任务/关系等**投影表**：由事件回放生成，可随时重建（Recovery 测试验证）。
- Schema 版本由 `user_version` + `schema_migrations` 表管理；迁移可测试、可回滚（备份先行）。
- 连接串显式 ` journal_mode=WAL`、`foreign_keys=ON`、`busy_timeout=5000`。

## 单写入者
所有写操作经 Platform host 单线程串行队列（与 Named Pipe 请求处理同一串行化点），从根上消除多写者锁竞争。

## 崩溃恢复
事件已提交 = 事实；投影可从事件重建。事件表即"操作意图登记 + 结果"的持久依据（对应宪法 6.4 事务一致性）。
