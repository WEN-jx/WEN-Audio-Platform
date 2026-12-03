# 实现状态与文档一致性对照

> 维护规则：**文档只写代码里有证据的事**。已实现 → 给代码位置；未实现 → 明确标 `未实现`；
> 已废弃 → 标 `已废弃` 并说明替代方案。不把规划写成已完成。
>
> 最近核对：2026-12-03（Platform 1.4 / 协议 1.4 / Schema 5）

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
| 命名管道传输 + JSON-RPC 帧 | `Protocol/Framing.cs`、`PipeServer.cs` | Integration 30 例（真实管道） |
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
| **事件产生路径与"改名/移动"判定**（1.2 修正） | `Protocol/PlatformServices.cs`、`SDK/PlatformClient.cs` | Integration 4 例（`EventEmissionTests`） |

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

**事件侧的具体缺口**（事件类型在 `EventType` 枚举与 `event-protocol.md` §3 里都定义了，
但 Platform 1.x **没有任何代码路径能产生它们**——不要写代码去等）：

| 事件 | 为什么发不出来 |
|------|----------------|
| `AssetDeleted` / `AssetRestored` | 没有"删除资产 / 恢复资产"的 API。文件消失请用 `SetAssetFileState(Missing)`，资产身份保留；这是刻意的——资产是逻辑实体，多位置下"某个位置的文件夹没了"不等于"素材被删了" |
| `AssetHashUpdated` | 没有"补算 / 修正已有资产哈希"的入口。新建与建版本时哈希随 `AssetCreated` / `AssetVersionCreated` 载荷携带 |
| `FolderChanged` / `LibraryChanged` | 没有专用入口。需要通知时用 `PublishDomainEvent`（事件类型为 `DomainEvent`），语义写在 `domain` + `eventName` |

对应地，**已确认会发出的**事件及其产生 API 见 `event-protocol.md` §3.1（含触发条件）。

## 3. 验证方式说明（避免"看起来通过"）

| 测试工程 | 性质 | 是否真实进程/管道/文件 |
|----------|------|------------------------|
| Unit | 直接调用类，真实 SQLite 临时文件 | 文件真实，无进程 |
| Contract | 纯序列化/常量 | — |
| Integration | 真起 Host（进程内）+ 真命名管道 + 真 SQLite + 真 SDK | **是** |
| Compatibility / Migration / Recovery / Concurrency / Security / Performance | 真实 SQLite 临时库 | 文件真实 |

工具类 `tools/MockCleaner`、`MockLibrary`、`MockAudioBus`、`ThirdPartyClient` 是**模拟客户端**，
它们的通过**不能**等同于真实 Cleaner / Library / Audio Bus 接入成功。

## 4. 本机能力说明书（1.3 新增，ADR-015）

### 4.1 真正完成（有代码 + 有测试，且在本机真实跑过）

| 能力 | 代码位置 | 证据 |
|------|----------|------|
| 注册表只读封装（32/64 视图、六种值类型） | `Discovery/NativeRegistry.cs` | 本机实测 HKLM x64 178 / x86 366 / HKCU 12 个 Uninstall 子键 |
| 已装软件发现 + 补丁/组件过滤 | `Discovery/Scanners/PcSoftwareScanner.cs` | 本机 556 条注册表项 → 162 条真实软件 |
| VST3 发现（bundle / 裸 DLL、moduleinfo、导出表） | `Discovery/Scanners/Vst3Scanner.cs` | 本机 65 个插件，名称/厂商/版本均来自真实清单 |
| VST2 发现（`VSTPluginMain` 入口判定） | `Discovery/Scanners/Vst2Scanner.cs` | 本机 4 个（含 1 个 x86 已正确标注架构不兼容） |
| 预设发现（4 种格式，按厂商×产品聚合） | `Discovery/Scanners/ContentScanners.cs` | 本机 21 个预设集 / 5517 个预设文件 |
| 本地模型发现（Ollama / GGUF / HF 缓存） | `Discovery/Scanners/LocalModelScanner.cs` | 本机无模型 → 0 条（如实的空结果） |
| CLI 发现 + 可选的 `--version` 探测 | `Discovery/Scanners/CliToolScanner.cs`、`CliProbe.cs` | 本机 24 个；探测后 11 个升到 `Invocable`（bash/git/dotnet/python/node/tig/wix/git-lfs/dotnet-dump/workbuddy-pdf） |
| SDK 发现（.NET SDK / 全局 npm） | `Discovery/Scanners/ContentScanners.cs` | 本机 .NET SDK 10.0.401 |
| 稳定身份（CID / ProductCode / 规格化名 / 路径） | `Discovery/ToolIdentity.cs` | Unit 6 例（含跨盘不换 ID、升级不换 ID） |
| 五级验证 + 只升不虚报 | `Discovery/CapabilityCatalog.cs` | 本机 277 条：215 Identified / 61 Verified / 1 Invocable / 0 Controllable |
| 消失只标 Missing 不删行 | `Storage/CapabilityStore.cs` | Unit + Integration 各 1 例 |
| 扫描账目（新增/更新/未变/消失/错误） | `CapabilityCatalog.DiscoverAsync` | Integration 3 例（含版本变化、目录删除） |
| 协议 5 方法 + 三档权限 | `Protocol/ProtocolHandler.cs`、`Security/Security.cs` | Integration 8 例（含越权拒绝） |
| SDK 5 方法 | `SDK/PlatformClient.cs` | Integration 全流程 |
| 命令行检查器（scan/list/verify/diag） | `tools/CatalogInspector` | 本机实跑，见 `reports/capability-catalog-acceptance.md` |

### 4.2 仅到"识别"级（有元数据，没有行为验证）

| 项 | 现状 |
|----|------|
| VST3 / VST2 加载 | 只确认 bundle 结构 + 二进制导出 `GetPluginFactory` / `VSTPluginMain`；**未加载** |
| 插件参数读取 | 能力已建模（`parameters`），等级固定 `Discovered`，无实现 |
| 插件音频处理 | 能力已建模（`process-audio`），等级固定 `Discovered`，无实现 |
| 软件 GUI 自动化 | 未建模到可执行程度；只在能力表里留了 `GuiAutomation` 这一调用方式枚举 |
| 预设"应用" | 只登记目录，不能施加到插件实例 |

### 4.3 未实现（明确不做或未开工）

| 项 | 说明 |
|----|------|
| `Controllable` 等级 | 需要参数化驱动 + 结果确认，本版本无任何样本；不拿"能启动"冒充 |
| 增量扫描 | 每轮全量，靠主键覆盖；插件上千后需按 mtime 跳过 |
| 音源库自定义根目录配置 | 目前靠 `extraRoots` 参数，尚无持久化配置项 |
| 插件内容指纹默认开启 | `ComputeSignatures` 默认关闭（要读整个二进制） |
| 自动化脚本主动发现 | 只扫 `extraRoots`，不遍历个人文档目录（避免越界） |

### 4.4 扫描器的三条纪律（接口契约，不是建议）

1. 只读：不启动、不修改、不删除任何东西（CLI 探测是唯一例外，且需显式允许）。
2. 失败进 `errors` 不抛出：一个目录没权限不该让整轮扫描失败。
3. 没证据就留 `null`：不猜厂商、不猜版本、不猜"应该能加载"。

## 5. 1.4 增补：增量扫描、音源库分类、插件探测协作

### 5.1 真正完成（有代码 + 有测试，且在本机真实跑过）

| 能力 | 代码位置 | 证据 |
|------|----------|------|
| 增量扫描（作用域签名 + 跳过复用） | `Discovery/CapabilityCatalog.cs`、`DiscoveryOptions.cs`（`ScanSignature`） | 本机：3.8 s → **0.44 s**，跳过 20 个作用域，`unchanged=279 updated=0` |
| 深度可控的目录签名（不漏就地升级） | `ScanSignature.ForTree` | Unit 1 例（深层文件改动签名必变）+ Integration `Test06` |
| 注册表活动签名（子键数 + 最新写入时间） | `NativeRegistry.SubKeyActivity` | 本机实测；只数子键会漏版本升级 |
| 扫描变化记录（Added/Updated/Moved/Restored/Missing） | `Storage/ScanStateStore.cs`、`CapabilityCatalog` | Unit 1 例跑六轮完整状态变迁；Integration 1 例 |
| 位置历史保留（旧路径标 `exists=false`） | `CapabilityCatalog.MergeLocationHistory` | Unit 1 例 |
| 音源库根目录管理（增删查） | `CapabilityCatalog`、`ProtocolHandler` | Unit 3 例 + Integration 1 例（含权限拒绝） |
| 音源库自动探测（名字 + 内容双校验） | `CapabilityCatalog.ProbeLibraryCandidates` / `LooksLikeAudioContent` | 本机：识别 `E://音源库`，挡掉 2 个 SteamLibrary |
| 库 / 素材目录分类 | `Scanners/ContentScanners.cs`（`SampleLibraryScanner`） | 本机 2 条 `SampleDirectory`（Krotos 1955 音频/4.6 GB，Waves 1626/269 MB）；Unit 4 例 |
| 插件探测上报与等级提升 | `CapabilityCatalog.ApplyPluginProbeAsync` | Unit 3 例 + Integration 2 例（含身份不可冒充） |
| CLI 双探测（`--version` + `--help`）与稳定性 | `CliProbe.cs` | 本机 24 个：11 个 `Invocable`（`Stable`）、3 个 `Unstable`、7 个 GUI `Absent` |
| 结构化能力说明（supports/doesNotSupport/确认/人工/费用/依赖/稳定性） | `Contracts/ToolModel.cs`、各扫描器 | 全部条目填充；Unit/Integration 断言字段存在 |
| GUI 自动化弱信号（控制台子系统 / `.tlb` / App Paths） | `PcSoftwareScanner.DetectAutomationSignals` | 只给弱信号，等级停在 `Discovered`，不启动程序 |

### 5.2 部分完成

| 项 | 现状 |
|----|------|
| 插件加载/参数/音频三级验证 | **契约与记账已完成**（`ReportPluginProbe`），但 Audio Bus 侧尚未接入，本机 69 个插件上报数为 0，全部停在 `Discovered` |
| `Controllable` 等级 | 提升逻辑已实现（`automationVerified=true` 时触发），无真实样本 |
| 音源库版本号 | 能从描述文件里正则读到就读，读不到留 `null`；`.nicnt` 是私有二进制格式，不强行解析 |

### 5.3 未实现

| 项 | 说明 |
|----|------|
| USN Journal 增量 | 需要管理员权限与常驻服务，与"单 Host 按需退出"冲突 |
| 按单插件粒度的缓存 | 目前跳到"作用域"级；插件上千后可按单插件 (mtime,size) 命中 |
| GUI 自动化实测 | 扫描期间不启动 GUI 程序，因此只能给弱信号，不能给结论 |
| Audio Bus 侧上报代码 | 属跨仓库改动，本轮未动（边界：不擅自修改其他仓库） |

### 5.4 本轮修掉的缺陷

| # | 问题 | 表现 | 处理 |
|---|------|------|------|
| 1 | 顶层目录签名漏掉就地升级 | 改 `moduleinfo.json` 版本后重扫 `updated=0` | 签名下探 2–3 层（`ForTree`） |
| 2 | 只数注册表子键漏掉版本升级 | 升级不改变子键数 | 加"最新写入时间" |
| 3 | 跳过的扫描器让 summary 显示"0 条" | 把"没变化"说成"什么都没有" | 复用库里记录并计入 `unchanged` |
| 4 | `NeedsReview` 每轮被判为"变化" | 6 条注册表残留每轮 `updated=6` | 只比"状态是否变了"，不再要求必须是 `Active` |
| 5 | 根目录吞并子库 | 音源盘根被当成一个库 | 根目录只在自带描述文件时成条，且不向下找描述文件 |
| 6 | 音频数与文件数共用上限 | Waves 的 1626 个音频被 20000 个文件挤成 107 | 两个上限分开 |
| 7 | 自动探测只看名字 | 2 个 SteamLibrary 被当成音源库 | 加内容校验（两层内 ≥5 个音频或描述文件） |

---

## 附录 A：2026-10-29 质量加固记录（实现缺陷修复，非文档不符）

| # | 缺陷 | 表现 | 处理 |
|---|------|------|------|
| A1 | SDK 事件订阅注册错位 | `SubscribeEventsAsync` 在**主管道**注册，却把那枚令牌拿到事件管道上 `Subscribe`。因 Host 按令牌全局查会话，功能凑巧可用，代价是每次订阅都在主管道留下一个永不使用的孤儿会话 | 注册与订阅都改在事件连接上完成，令牌取该连接自己的（`PlatformClient.RegisterAsync`） |
| A2 | 会话只增不减 | `ApplicationRegistry._sessions` 从无删除路径，客户端每连一次就永久留一条会话，直到 Host 进程退出 | `PipeConnection.Token` + `ProtocolHandler.OnConnectionClosed` 在连接 finally 里回收；`ApplicationRegistry.Unregister` |
| A3 | 性能测试污染工作区 | 每次跑测试都往 `reports/performance-results.md` 追加三行，`git status` 永远是脏的 | 改为写系统临时目录并打印到测试输出，报告由人工整理 |
| A4 | 无调用方的公开成员 | `LoopGuard.TrackedChains`、`ApplicationStore.TouchAsync`、`EventDispatcher.SubscriptionCount`、`AuthorizationService.RequiresCapability` | 前三个删除；`RequiresCapability` 换成可枚举的 `MethodsWithRequirements`，供一致性测试使用 |
| A5 | 方法清单可能漂移 | 加方法时忘了登记 `AllMethods()`，或登记了却没接进分发 switch，能力协商看着正常、真调才发现 | 新增 `MethodRegistryTests`：常量无重名、常量集 == `SupportedMethods`、授权表引用的方法都已登记、每个方法都真的被 Host 分发 |
| A6 | 改名被误报成移动 | `UpdateAssetLocation`（Cleaner/Library 实际调用的老路径）无论只是改名还是真搬了目录，一律发 `AssetMoved`。结果 `AssetRenamed` 在真实应用路径上**永不产生**，Library V3 的"重命名同步"根本没有可用事件 | 按规范化后的目录是否相同判定：目录不变发 `AssetRenamed`（带 `oldFileName`/`newFileName`），变了才发 `AssetMoved`（`BuildLocationChangedEvent`） |
| A7 | `isRename` 靠调用方自述 | `AssetFileMoveRequest.IsRename` 是 `bool` 默认 `false`，漏传就把改名当成移动，且平台无从察觉 | 改 `bool?`：`null`（默认）由平台按目录判定，显式传值以调用方为准。SDK 参数同步改可空 |
| A8 | 关系建了但不发事件 | `CreateAssetVersion` 在 `sourceAssetId` 非空时新建了 `AssetRelationship` 并写进资产，却只发 `AssetVersionCreated`。消费方只能靠翻版本载荷去猜关系 | 同一写事务里追加 `AssetRelationshipCreated`，两条事件都投递，sequence 保证先后 |

> 说明：A1/A2 属于会随运行时长累积的资源问题（会话数、内存），不是数据正确性问题；
> 已用 `SessionLifecycleTests` 固定住"连一次接一次不留残留"的行为。
> A6–A8 属于"事件类型发错或缺失"——调用方照样拿到成功响应，只有消费者会做错事，
> 因此必须靠测试钉住：`EventEmissionTests` 4 例覆盖同目录改名、跨目录移动、
> 缺省 `isRename` 的判定、派生版本的双事件（含 sequence 先后与关系可查回）。
