# WEN Audio Platform 1.4 — API 参考

> 发行版本：2.0.0 ｜ 协议：1.4（最低客户端 1.0）｜ 传输：Named Pipe + JSON-RPC 2.0（帧=单行 JSON + `\n`，上限 16MiB）
> 方法名常量：`src/WEN.Audio.Contracts/JsonRpcModel.cs` → `Methods`（47 个 Host 方法 + 1 个通知）
> 能力授权表：`src/WEN.Audio.Security/Security.cs` → `AuthorizationService`（枚举能力 + 字符串声明按“或”合并）
> 通用接口：`docs/Spec/universal-interface.md`；决策：`docs/ADR/ADR-011-universal-domain-interface.md`

## 0. 通用约定

- 调用前必须 `RegisterApplication`；缺令牌或令牌无效 → `TOKEN_INVALID(-32002)`
  （注：`UNAUTHORIZED(-32001)` 保留给"有令牌但身份不被接受"的场景，当前无路径返回它）。
- 所有时间 ISO-8601 UTC；所有枚举字符串；null 字段省略（见《数据模型规范》§3）。
- 通知：Host → 客户端 `PlatformEvent`（params = 完整 EventEnvelope）。
- 幂等键：所有写方法接受可选 `idempotencyKey`，同键同参返回首次结果；领域事件同键返回原事件。
- 1.x 为增量协议：1.0 客户端仍可连接（`MinClientProtocolVersion = "1.0"`）；新方法/字段必须先探测
  （`SupportsMethod` / `SupportsFeature`）。

## 1. 连接与发现（6）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `Ping` | — | `{ pong, serverTime }` | 无 |
| `RegisterApplication` | `applicationId, displayName, version, kind, capabilities[], protocolVersion?, domains[]?, capabilityDeclarations[]?` | `{ token, protocolVersion, serverTime }` | 无 |
| `GetPlatformInfo` | — | `{ protocolVersion, contractVersion, hostVersion, minClientProtocolVersion, supportedMethods[], protocolFeatures[], serverTime }` | 无 |
| `CheckCompatibility` | `clientProtocolVersion` | `{ compatible, protocolVersion, minClientProtocolVersion, reason? }` | 无 |
| `GetApplicationCapabilities` | — | `ApplicationCapabilities[]`（含域、能力声明、协议版本） | 无 |
| `ListApplications` | — | `ApplicationCapabilities[]`（v1.1 应用发现别名） | 无 |

**兼容规则**（CheckCompatibility）：主版本相同 且 客户端 ≥ `minClientProtocolVersion` → 兼容。
（例：服务端 1.2/最低 1.0：客户端 1.0/1.1/1.2 兼容；0.9/2.0 不兼容。）

`ProtocolFeatures` 当前包括（8 项）：`application-domains`、`capability-declarations`、
`object-references`、`domain-events`、`domain-tasks`、`audio-bus`、
`file-identity`（1.2）、`delivery-tracking`（1.2）。

## 2. 通用域（1.1）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `PublishDomainEvent` | `DomainEventPublishRequest` | `EventEnvelope`（`eventType=DomainEvent`） | `platform.event.publish` 声明 |

`DomainEventPublishRequest`：
`domain, eventName, subject?, objects[], payload, correlationId?, causationId?, taskId?, idempotencyKey?`。

- `subject` / `objects` 使用 `PlatformObjectRef { domain, type, id, applicationId?, displayName?, metadata? }`。
- 不要求 `assetId`；Audio Bus 的设备/会话/路由/快照使用 `domain="wen.audio.bus"`。
- 同一应用内同一 `idempotencyKey` 重复发布返回原 `eventId` / `sequence`，不重复追加，也不重复推送；
  幂等键按应用隔离。

## 3. 资产域（10）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetAsset` | `assetId` | Asset / null | Search |
| `ResolveAsset` | `assetId` | `AssetLocationResolveResult`（身份→当前位置） | Search / Resolve |
| `SearchAssets` | `AssetSearchQuery` | `PagedResult<Asset>` | Search |
| `GetAssetLocation` | `assetId` | `AssetLocationResolveResult`（`assetId, state, contentId?, locations[], primaryPath?`） | Search |
| `GetAssetRelationships` | `assetId` | `AssetRelationship[]` | Search |
| `CreateAsset` | `AssetDraft` | Asset（发 AssetCreated） | AssetManagement |
| `UpdateMetadata` | `assetId, metadata?, user?, idempotencyKey?` | Asset（发 AssetMetadataChanged） | Tag |
| `CreateAssetVersion` | `assetId, reason, newContentHash?, processingParameters?, processingTool?, sourceAssetId?, operationId?, taskId?` | Asset（发 AssetVersionCreated） | AssetManagement |
| `PublishAsset` | `path, sourceAssetId, contentHash?, displayName?, tool?, parameters?, taskId?` | Asset（插件/DAW 发布产物，宪法 1.4） | Publish |
| `UpdateAssetLocation` | `assetId, newPath, oldPath?, operationId?` | Asset（发 AssetMoved，**Asset ID 不变**） | Move / Rename |

> 资产域是 `wen.audio.asset` 的既有实现；1.1 不改变 Asset ID / Content ID / 资产事件语义。

## 3b. 公共文件身份（1.2 / ADR-012）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `BindAssetFile` | `assetId, path, contentHash?, fileSize?` | `AssetFileRecord`（幂等） | AssetManagement / Organize / Scan |
| `MoveAssetFile` | `fileId, newPath, isRename?, operationId?, contentHash?, fileSize?` | `AssetFileRecord`（发 AssetRenamed 或 AssetMoved） | Rename / Move / Organize / AssetManagement |
| `SetAssetFileState` | `fileId, state`（`Active` / `Missing` / `OfflineVolume`） | `AssetFileRecord`（只改状态，FileId 与位置历史不变） | AssetManagement / Organize / Scan |
| `ListAssetFiles` | `assetId, includeHistory?`（默认 true） | `AssetFileRecord[]` | Search / Resolve / AssetManagement / Scan / Organize |
| `GetAssetFileByPath` | `path` | `{ found, file? }` | Search / Resolve / AssetManagement / Scan / Organize |

`AssetFileRecord`：`fileId, assetId, locationId, path, state, contentHash?, fileSize?, createdAt, updatedAt`。

规则：

- `BindAssetFile` 幂等：同一 (资产, 路径) 返回同一 `fileId` / `locationId`。
- 路径已属于**另一个资产** → `ASSET_FILE_PATH_CONFLICT`，不静默改绑。
- `MoveAssetFile` 保持 `fileId` 不变，产生新 `locationId`，旧行转 `state=Superseded`（历史可查）。
- `MoveAssetFile` 的 `isRename` 省略时由 Platform 判定（规范化后比较新旧目录是否相同）；
  显式传值则以调用方为准。事件类型据此选择 `AssetRenamed` 或 `AssetMoved`。
  同理 `UpdateAssetLocation` 也按目录是否变化自动选择事件类型，不依赖调用方声明。
- 路径必须为绝对路径；相对路径 → `INVALID_PARAMS`。
- 一个资产可有多个文件（多副本），因此 `assetId` 不唯一。

## 3c. 本机能力说明书（1.3 / ADR-015）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `DiscoverTools` | `kinds?, deep?, allowProcessProbe?, extraRoots?, rootsOnly?` | `DiscoverySummary` | `platform.capability.discover` |
| `ListTools` | `kinds?, states?, minLevel?, maxRisk?, text?, limit?, offset?` | `ToolRecord[]` | `platform.capability.read` |
| `GetTool` | `toolId` | `ToolRecord` | `platform.capability.read` |
| `VerifyTools` | `toolIds?`（空=全部）, `allowProcessProbe?` | `ToolVerificationResult[]` | `platform.capability.verify` |
| `GetToolCatalog` | 同 `ListTools` 的筛选参数 | `ToolCatalogDocument` | `platform.capability.read` |

`DiscoverySummary`：`runId, startedAt, completedAt, totalFound, added, updated, unchanged, missing,
byKind, errors[], elapsedMilliseconds`。

`ToolVerificationResult`：`toolId, name, previousLevel, level, state, note, changed`。

`ToolCatalogDocument`：`schemaVersion, generatedAt, hostVersion, protocolVersion, machineName,
toolCount, tools[], statistics{}, caveats[]`。

规则：

- `rootsOnly=true` 时**只扫 `extraRoots`**，不读注册表、不扫标准安装位置——用于定向扫描与可重复验收。
- `allowProcessProbe` 默认 `false`。为 `true` 时才会执行 `--version` 探测，且有 3 秒超时、
  杀进程树、不走 shell、**跳过 GUI 程序**四道约束。
- `missing` 只针对本轮真正扫过的 `kinds` 计算；只扫 VST3 不会把已装软件标成消失。
- `VerifyTools` 只复核位置与证据，等级**只会保持或下降**；唯一例外是 CLI 重新探测成功拿到新证据。
- 未知 `toolId` → `TOOL_NOT_FOUND(-32080)`。
- `caveats` 是返回值的正式组成部分：它说明本份文档"不知道什么"，下游不得忽略。

## 3d. 扫描历史 / 音源库 / 插件探测（1.4 / ADR-016）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetScanHistory` | `limit?`（默认 10）, `runId?` | `ScanRunInfo[]`；给 `runId` 时含 `changes[]` | `platform.capability.read` |
| `ListLibraryRoots` | — | `LibraryRoot[]` | `platform.capability.read` |
| `AddLibraryRoot` | `path`, `label?` | `LibraryRoot` | `platform.capability.configure` |
| `RemoveLibraryRoot` | `path` | `{ removed, path }` | `platform.capability.configure` |
| `ReportPluginProbe` | `toolId?`/`cid?`, `load`, `parametersReadable?`, `parametersWritable?`, `audioProcessed?`, `automationVerified?`, `notes?` | `PluginProbeApplyResult` | `platform.capability.verify` |

`ScanRunInfo`：`runId, startedAt, completedAt, totalFound, added, updated, unchanged, missing, moved,
incremental, skippedScopes[], elapsedMilliseconds, changes[]`。

`LibraryRoot`：`path, label?, source(user|auto), addedAt, isAvailable, discoveredCount`。

`PluginProbeApplyResult`：`matched, toolId?, previousLevel, level, raisedCapabilities[], note`。

规则：

- `DiscoverTools.incremental`（默认 `true`）：作用域签名不变则跳过，并复用库里记录计入 `unchanged`。
  设 `false` 强制全量。
- `missing` 只针对本轮真正扫过的类型；被跳过的类型不参与判定。
- `AddLibraryRoot` 立即校验目录存在，不存在返回 `LIBRARY_ROOT_UNAVAILABLE(-32084)`。
- `RemoveLibraryRoot` 只删配置，**不动磁盘上的任何文件**；未登记返回 `LIBRARY_ROOT_NOT_FOUND(-32083)`。
- `ReportPluginProbe` 的 `reportedBy` **由 Host 从会话注入**，请求里没有这个字段。
  匹配不到插件时 `matched=false`，但原始上报仍会入库（可能插件还没扫描）。
- 等级提升严格按"实测到的那一级"：`load=Loaded` 只抬 `host-load`，不会连带抬 `process-audio`。

## 3e. WEN 音频生态（1.4）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetEcosystemSnapshot` | — | `EcosystemSnapshot`（自有产品 + 双流关系 + 外部工具汇总） | 无（注册即可） |
| `ListProducts` | — | `ProductManifest[]`（全部自有产品与实时运行状态） | 无（注册即可） |
| `GetProductManifest` | `productId` | `ProductManifest`（16 项结构化登记） | 无（注册即可） |

**只读**：这三个方法不改变任何状态，也不中转产品之间的业务调用。
运行状态由"静态登记 + 当前在线会话"合并得出，**不要求四个产品同时启动**；
未启动的产品报 `Offline`，尚未建库的产品（目前是 `wen.sound-designer`）报 `PendingIntegration`。

外部工具部分只给数量与按类型的计数，不给路径——路径枚举没有必要，且会把本机信息暴露给所有注册方。



| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `SubscribeEvents` | `fromSequence?`（重连补拉起点） | 确认 + 后续 `PlatformEvent` 推送 | 无（注册即可） |
| `AcknowledgeEvent` | `sequence` | 推进本应用游标 | 无 |
| `PublishDomainEvent` | 见 §2 | `EventEnvelope` | `platform.event.publish` |
| `GetDeliveryFailures` | `applicationId?` | `EventDeliveryFailure[]`（投递失败诊断，事件本体仍在日志中） | 无（只看自己） |

订阅走**独立连接**（SDK 自动管理）：推送与请求/响应分离，ACK 走控制连接。
断线重连：SDK 以本地已 ACK 游标为 `fromSequence` 自动补拉，**至少一次**。
1.0 客户端会收到 1.1 事件但可安全忽略未知字段；1.1 客户端应同时处理强类型事件与 `DomainEvent`。

## 5. 任务域（8）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `CreateTask` | `TaskCreateRequest`（支持 `type=DomainTask`、`domain`、`taskName`、`inputObjects[]`） | TaskRecord | Organize / AssetManagement 或 `platform.task.initiate` |
| `AcceptTask` | `taskId` | TaskRecord | 目标应用 |
| `UpdateTaskStatus` | `taskId, status, waitingReason?` | TaskRecord | 目标应用 |
| `FailTask` | `taskId, error` | TaskRecord（幂等） | **仅执行方** |
| `CompleteTask` | `taskId, result, idempotencyKey` | TaskRecord（幂等） | **仅执行方** |
| `GetTaskResult` | `taskId` | TaskRecord / null | **仅参与方**（发起方或执行方） |
| `ListPendingTasks` | — | TaskRecord[]（目标是本应用的待接手任务） | 无（注册即可） |
| `CancelTask` | `taskId, reason?` | TaskRecord（幂等） | **发起方或执行方** |

> 资产任务继续使用 `inputAssets/outputAssets/changes`；通用任务使用
> `inputObjects/outputObjects/objectChanges`。两者可并存，但 DomainTask 不要求 Asset ID。
> 授权规则（ADR-014）：任务状态只能由参与方改动。发起方与执行方都可 `CancelTask`；
> `FailTask` 仅执行方（发起方想放弃请用 Cancel）；非参与方一律 `TASK_NOT_AUTHORIZED(-32024)`，
> 目标不匹配时 `TASK_NOT_TARGETED_AT_YOU(-32022)`。无 Host 特权绕过。

## 6. 操作域（1）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `ReportOperation` | `operationId, type, status, details?, assetIds?` | 完成回执 | Scan/Organize/Move/Rename/Delete/Restore（按 type） |

操作生命周期：`ReportOperationStartedAsync`（返回 operationId）→ 执行 →
`ReportOperation`/`CompleteOperationAsync(status=Completed/Failed/Aborted, details?)`
→ 对应 OperationStarted/Completed/Failed 事件。`batchId` 用于跨系统对账（Cleaner Operations.BatchId）。

## 7. 错误返回

所有错误见《错误码规范》。令牌缺失/无效 → `-32002 TOKEN_INVALID`；
越能力调用 → `-32003 CAPABILITY_DENIED`；越权改任务 → `-32024 TASK_NOT_AUTHORIZED`；
路径已绑定其他资产 → `-32071 ASSET_FILE_PATH_CONFLICT`；领域事件因果环 → `-32060 EVENT_LOOP_DETECTED`。

## 8. SDK 对照（C#）

`src/WEN.Audio.SDK/PlatformClient.cs` 提供对应强类型方法：
连接注册、应用发现、资产 API、`PublishDomainEventAsync`、`CreateDomainTaskAsync`、
事件订阅独立连接、自动补拉，以及 `SupportsMethod` / `SupportsFeature` / `InvokeAsync<T>` 版本探测逃生舱。

第三方语言接入见 `handoff/ThirdParty_Integration_Guide.md`（JSON-RPC over Named Pipe 可直接实现）。
