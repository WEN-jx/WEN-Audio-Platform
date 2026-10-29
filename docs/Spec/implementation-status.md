# 实现状态与文档一致性对照

> 维护规则：**文档只写代码里有证据的事**。已实现 → 给代码位置；未实现 → 明确标 `未实现`；
> 已废弃 → 标 `已废弃` 并说明替代方案。不把规划写成已完成。
>
> 最近核对：2026-10-29（Platform 1.2 / 协议 1.2 / Schema 3）

## 1. 本轮修正的文档与代码不符项

| # | 文档原声明 | 代码实际 | 处理 |
|---|-----------|----------|------|
| 1 | `MigrationRunner` 注释"失败自动回滚并保留备份" | 只回滚，**从未备份** | 已修：实现备份 + 校验（`MigrationBackup.cs`，ADR-013） |
| 2 | api-reference：`GetTaskResult` 能力"无（注册即可）" | 仅参与方可读 | 已修文档；代码加 `GetForParticipantAsync`（`TaskManager.cs`，ADR-014） |
| 3 | api-reference：`CancelTask` "发起方 / Host" | 发起方或执行方；无 Host 特权分支 | 已修文档 |
| 4 | api-reference：`FailTask` 能力"目标应用" | 1.1 实际**无任何归属校验** | 已修代码（ADR-014） |
| 5 | api-reference：未注册调用 → `UNAUTHORIZED(-32001)` | 实际返回 `TOKEN_INVALID(-32002)` | 已修文档 |
| 6 | api-reference：`GetAssetLocation` 返回 `AssetLocation[]` | 实际返回 `AssetLocationResolveResult`（含状态与主路径） | 已修文档 |
| 7 | api-reference：`CheckCompatibility` 返回 `minSupported / serverProtocolVersion` | 实际字段为 `protocolVersion / minClientProtocolVersion` | 已修文档 |
| 8 | api-reference：`ProtocolFeatures` 只有 6 项 | 1.2 起 8 项（+`file-identity`、`delivery-tracking`） | 已修文档 |
| 9 | api-reference：`Methods` 共 28 个 | 1.2 起 33 个（+5） | 已修文档 |
| 10 | schema：备份目录 `backup/` | 实际 `backups/`（`StorageOptions.BackupDirectoryName`） | 已修文档 |
| 11 | schema：表清单"v1，10 表" | 1.2 起 12 表（+`asset_file_map`、`event_delivery_failures`） | 已补 v3 章节 |
| 12 | schema：备份验证"表数 ≥10" | 实际为 `integrity_check` + `schema_migrations` 行数一致 | 已修文档 |
| 13 | schema：迁移规则无备份要求 | 1.2 起强制备份 | 已补规则 |
| 14 | data-model：无 FileId / LocationId | 1.2 起存在（`FileModel.cs`、`Ids.cs`） | 已补章节（ADR-012） |
| 15 | data-model：`AssetSearchQuery.libraryIds[]` / `categoryId` 声明可用 | 存储层**静默忽略**这两个过滤条件 | 已修代码 + 补测试 |
| 16 | data-model：标题 1.0 / Schema 1 | 1.2 / Schema 3 | 已修 |
| 17 | event-protocol：无重试与失败记录说明 | 1.1 失败即静默丢弃 | 已修代码 + 补文档（ADR-014） |
| 18 | task-protocol：无授权矩阵 | 1.1 无归属校验 | 已补文档 + 代码 |
| 19 | error-codes：缺 3 个码 | 1.2 新增 `-32024 / -32070 / -32071` | 已补 |
| 20 | README：版本与测试数字为 1.1 / 107 例 | 1.2 / 146 例 | 已修 |

## 2. 能力真实状态（按"有没有可运行的证据"分级）

### 2.1 真正完成（有代码 + 有测试，且测试跑过）

| 能力 | 代码位置 | 证据 |
|------|----------|------|
| 命名管道传输 + JSON-RPC 帧 | `Protocol/Framing.cs`、`PipeServer.cs` | Integration 20 例（真实管道） |
| SQLite 存储 + WAL + 单写入者 | `Storage/PlatformDatabase.cs` | Unit / Concurrency |
| Schema 迁移 + 迁移前备份 | `Storage/Migrations.cs`、`MigrationBackup.cs` | Migration 10 例 |
| 资产身份 AssetId | `Contracts/Ids.cs` | Unit 身份用例 |
| **文件身份 FileId / LocationId**（1.2 新增） | `Storage/AssetFileStore.cs` | Unit 9 例 + Integration 5 例 |
| 内容哈希 ContentId（SHA-256 规范字符串） | `Contracts/Ids.cs` | Contract |
| 事件日志 + 游标补拉 + 幂等键 | `Storage/EventStore.cs`、`Events/Events.cs` | Integration / Unit |
| **投递有限重试 + 失败记录**（1.2 新增） | `Events/Events.cs` | Unit 5 例 |
| 任务状态机 + 幂等完成 | `Tasks/TaskManager.cs` | Unit + Integration |
| **任务参与方授权**（1.2 新增） | `Tasks/TaskManager.cs` | Unit 7 例 + Integration |
| 能力授权（枚举 + 字符串声明按或合并） | `Security/Security.cs` | Security 6 例 |
| 管道 DACL（仅当前用户） | `Security/Security.cs` | Security |
| SDK（C#）+ 版本探测逃生舱 | `SDK/PlatformClient.cs` | Integration |
| 1.1 通用域事件/任务 | `Protocol/PlatformServices.cs` | Integration / UniversalInterface |

### 2.2 仅接口完成（有契约，无实现或只有部分实现）

| 能力 | 现状 |
|------|------|
| `Package`（素材包） | 契约中**没有**该实体；包级关系只能靠 `asset_relationships` + 应用侧表达 |
| `Fingerprint` / 音频 PCM 哈希 | **不存在**。Platform 只接受应用上报的字节级 SHA-256，自己不算哈希 |
| Library 归属过滤 / 分类过滤 | 1.2 起可用，但实现是 `document LIKE`，**非索引**；大数据量下需改为投影列 |
| `ReportOperation` 的删除能力 | `OperationType.Delete` 存在，但 `Capability` 枚举里**没有 Delete**，删除操作靠其他能力放行 |
| 文档级 Schema（JSON Schema 文件） | 契约以 C# DTO + 契约测试为准，未产出独立 JSON Schema 文件 |
| 多语言 SDK | 只有 C#；其他语言按 `handoff/ThirdParty_Integration_Guide.md` 直接说 JSON-RPC |

### 2.3 尚未实现（明确不做或未开工）

| 项 | 说明 |
|----|------|
| 恰好一次（exactly-once）投递 | 设计上只承诺至少一次 + 幂等；不做 |
| 跨应用死信队列自动重放 | 失败记录可查，但不自动重放 |
| 迁移期客户端连接协调（暂停/排空） | 靠启动顺序与单写入者保证，无显式握手 |
| 备份保留按天数/容量 | 当前按份数（3 份） |
| Cleaner / Library 侧的接入代码 | **属于后续阶段**，本轮不动两个应用的业务代码 |

## 3. 验证方式说明（避免"看起来通过"）

| 测试工程 | 性质 | 是否真实进程/管道/文件 |
|----------|------|------------------------|
| Unit | 直接调用类，真实 SQLite 临时文件 | 文件真实，无进程 |
| Contract | 纯序列化/常量 | — |
| Integration | 真起 Host（进程内）+ 真命名管道 + 真 SQLite + 真 SDK | **是** |
| Compatibility / Migration / Recovery / Concurrency / Security / Performance | 真实 SQLite 临时库 | 文件真实 |

工具类 `tools/MockCleaner`、`MockLibrary`、`MockAudioBus`、`ThirdPartyClient` 是**模拟客户端**，
它们的通过**不能**等同于真实 Cleaner / Library / Audio Bus 接入成功。

---

## 附录 A：2026-10-29 质量加固记录（实现缺陷修复，非文档不符）

| # | 缺陷 | 表现 | 处理 |
|---|------|------|------|
| A1 | SDK 事件订阅注册错位 | `SubscribeEventsAsync` 在**主管道**注册，却把那枚令牌拿到事件管道上 `Subscribe`。因 Host 按令牌全局查会话，功能凑巧可用，代价是每次订阅都在主管道留下一个永不使用的孤儿会话 | 注册与订阅都改在事件连接上完成，令牌取该连接自己的（`PlatformClient.RegisterAsync`） |
| A2 | 会话只增不减 | `ApplicationRegistry._sessions` 从无删除路径，客户端每连一次就永久留一条会话，直到 Host 进程退出 | `PipeConnection.Token` + `ProtocolHandler.OnConnectionClosed` 在连接 finally 里回收；`ApplicationRegistry.Unregister` |
| A3 | 性能测试污染工作区 | 每次跑测试都往 `reports/performance-results.md` 追加三行，`git status` 永远是脏的 | 改为写系统临时目录并打印到测试输出，报告由人工整理 |
| A4 | 无调用方的公开成员 | `LoopGuard.TrackedChains`、`ApplicationStore.TouchAsync`、`EventDispatcher.SubscriptionCount`、`AuthorizationService.RequiresCapability` | 前三个删除；`RequiresCapability` 换成可枚举的 `MethodsWithRequirements`，供一致性测试使用 |
| A5 | 方法清单可能漂移 | 加方法时忘了登记 `AllMethods()`，或登记了却没接进分发 switch，能力协商看着正常、真调才发现 | 新增 `MethodRegistryTests`：常量无重名、常量集 == `SupportedMethods`、授权表引用的方法都已登记、每个方法都真的被 Host 分发 |

> 说明：A1/A2 属于会随运行时长累积的资源问题（会话数、内存），不是数据正确性问题；
> 已用 `SessionLifecycleTests` 固定住"连一次接一次不留残留"的行为。
