# WEN Audio Platform 1.0 — API 参考

> 版本：1.0.0 ｜ 传输：Named Pipe + JSON-RPC 2.0（帧=单行 JSON + `\n`，上限 16MiB）
> 方法名常量：`src/WEN.Audio.Contracts/JsonRpcModel.cs` → `Methods`（26 个，冻结）
> 能力授权表：`src/WEN.Audio.Security/Security.cs` → `AuthorizationService`（方法→能力映射）

## 0. 通用约定

- 调用前必须 `RegisterApplication`；未注册调用业务方法 → `UNAUTHORIZED`。
- 所有时间 ISO-8601 UTC；所有枚举字符串；null 字段省略（见《数据模型规范》§3）。
- 通知：Host → 客户端 `PlatformEvent`（params = 完整 EventEnvelope）。
- 幂等键：所有写方法接受可选 `idempotencyKey`，同键同参返回首次结果，同键异参报冲突。

## 1. 连接与发现（5）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `Ping` | — | `{ pong, serverTime }` | 无 |
| `RegisterApplication` | `applicationId, displayName, version, kind, capabilities[]` | `{ token, protocolVersion, serverTime }` | 无 |
| `GetPlatformInfo` | — | `{ protocolVersion, contractVersion, hostVersion, minClientProtocolVersion, supportedMethods[], serverTime }` | 无 |
| `CheckCompatibility` | `clientProtocolVersion` | `{ compatible, minSupported, serverProtocolVersion, reason? }` | 无 |
| `GetApplicationCapabilities` | — | `ApplicationCapabilities[]` | 无 |

**兼容规则**（CheckCompatibility）：主版本相同 且 客户端 ≥ `minClientProtocolVersion` → 兼容。
（例：服务端 1.0/最低 1.0：客户端 1.0/1.5 兼容；0.9/2.0 不兼容。）

## 2. 资产域（10）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetAsset` | `assetId` | Asset / null | Search |
| `ResolveAsset` | `assetId` | `AssetLocationResolveResult`（身份→当前位置） | Search / Resolve |
| `SearchAssets` | `AssetSearchQuery` | `PagedResult<Asset>` | Search |
| `GetAssetLocation` | `assetId` | `AssetLocation[]` | Search |
| `GetAssetRelationships` | `assetId` | `AssetRelationship[]` | Search |
| `CreateAsset` | `AssetDraft` | Asset（发 AssetCreated） | AssetManagement |
| `UpdateMetadata` | `assetId, metadata?, user?, idempotencyKey?` | Asset（发 AssetMetadataChanged） | Tag |
| `CreateAssetVersion` | `assetId, reason, newContentHash?, processingParameters?, processingTool?, sourceAssetId?, operationId?, taskId?` | Asset（发 AssetVersionCreated） | AssetManagement |
| `PublishAsset` | `path, sourceAssetId, contentHash?, displayName?, tool?, parameters?, taskId?` | Asset（插件/DAW 发布产物，宪法 1.4） | Publish |
| `UpdateAssetLocation` | `assetId, newPath, oldPath?, operationId?` | Asset（发 AssetMoved，**Asset ID 不变**） | Move / Rename |

## 3. 事件域（2）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `SubscribeEvents` | `fromSequence?`（重连补拉起点） | 确认 + 后续 `PlatformEvent` 推送 | 无（注册即可） |
| `AcknowledgeEvent` | `sequence` | 推进本应用游标 | 无 |

订阅走**独立连接**（SDK 自动管理）：推送与请求/响应分离，ACK 走控制连接。
断线重连：SDK 以本地已 ACK 游标为 `fromSequence` 自动补拉，**至少一次**。

## 4. 任务域（7）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `CreateTask` | `TaskCreateRequest` | TaskRecord | Organize |
| `AcceptTask` | `taskId` | TaskRecord | Organize |
| `UpdateTaskStatus` | `taskId, status, waitingReason?` | TaskRecord | Organize |
| `FailTask` | `taskId, error` | TaskRecord | Organize |
| `CompleteTask` | `taskId, result, idempotencyKey` | TaskRecord（幂等） | Organize |
| `GetTaskResult` | `taskId` | TaskResult | Organize |
| `ListPendingTasks` | — | TaskRecord[]（本应用可接手） | Organize |
| `CancelTask` | `taskId, reason?` | TaskRecord | Organize |

> 注：CancelTask 仅发起方/Host 调用；执行方调用非目标任务 → `TASK_NOT_TARGETED_AT_YOU`。

## 5. 操作域（1）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `ReportOperation` | `operationId, type, status, details?, assetIds?` | 完成回执 | Scan/Organize/Move/Rename/Delete/Restore（按 type） |

操作生命周期：`ReportOperationStartedAsync`（返回 operationId）→ 执行 →
`ReportOperation`/`CompleteOperationAsync(status=Completed/Failed/Aborted, details?)`
→ 对应 OperationStarted/Completed/Failed 事件。`batchId` 用于跨系统对账（Cleaner Operations.BatchId）。

## 6. 错误返回

所有错误见《错误码规范》。未注册调用 → `-32001 UNAUTHORIZED`；
越能力调用 → `-32003 CAPABILITY_DENIED`（Security 测试负向验证覆盖）。

## 7. SDK 对照（C#）

`src/WEN.Audio.SDK/PlatformClient.cs` 提供对应强类型方法（连接注册 + 25 个 API + 事件订阅独立连接 + 自动补拉）。
第三方语言接入见 `handoff/ThirdParty_Integration_Guide.md`（JSON-RPC over Named Pipe 可直接实现）。
