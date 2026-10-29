# WEN Audio Platform 1.1 — 事件协议规范

> 版本：1.1.0（1.0 事件语义不变 + DomainEvent）｜ Schema：1.0 / 1.1 ｜ 状态：已冻结（ADR-007/ADR-011）
> 实现：`EventEnvelope`/Payload（`src/WEN.Audio.Contracts/EventsModel.cs`）、`EventStore`/`LoopGuard`/`EventDispatcher`（`src/WEN.Audio.Events/`）

## 1. 目标与不变量（宪法第 6 部分）

1. **不丢**：事件持久化后任何消费者断线重连可从游标补拉（事件溯源，events 表为事实源）。
2. **不重**：消费者幂等——同一 `IdempotencyKey` 的破坏性动作不得执行两次。
3. **不乱**：全局单调 `Sequence` 保证顺序；消费者按 Sequence 排序处理。
4. **不死循环**：`LoopGuard` 因果链签名去重，A→B→A 的自动互相响应必须被拦下。
5. **不可变**：事件一经持久化不得修改/删除（只追加）。

## 2. 事件信封 EventEnvelope

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| `eventId` | string | 是 | 事件唯一 ID（UUIDv7 字符串） |
| `eventType` | enum | 是 | 19 种，见 §3 |
| `schemaVersion` | string | 是 | Payload schema 版本（如 "1.0"），与协议版本分离 |
| `sourceApplicationId` | string | 是 | 产生事件的应用 |
| `assetId` | AssetId? | 否 | 关联资产 |
| `contentId` | string? | 否 | `sha256:<hex>` |
| `operationId` / `taskId` | string? | 否 | 关联操作/任务 |
| `sequence` | long | 是 | 全局单调序号，**Host 持久化时分配**；未持久化为 0 |
| `occurredAt` | ISO-8601 | 是 | 生产者时钟 UTC |
| `payload` | object | 是 | 类型化载荷（强类型见 §4） |
| `correlationId` | string? | 否 | 业务关联 ID（跨应用对账） |
| `causationId` | string? | 否 | 因果链：本事件由哪条事件触发（LoopGuard 依据） |
| `idempotencyKey` | string | 是 | 幂等键 |

## 3. 事件类型清单（19 种）

**资产域（0-10）**：AssetCreated, AssetMoved, AssetRenamed, AssetDeleted, AssetRestored,
AssetMetadataChanged, AssetHashUpdated, AssetVersionCreated, AssetRelationshipCreated,
FolderChanged, LibraryChanged。

**操作域（11-13）**：OperationStarted, OperationCompleted, OperationFailed。

**任务域（14-18）**：TaskCreated, TaskAccepted, TaskCompleted, TaskFailed, TaskCancelled。

> `FolderChanged`/`LibraryChanged` 的权威数据在来源应用，事件仅作变更通知（Platform 不复制库业务数据）。

### 3.1 事件由哪个 API 产生

订阅方常问的不是"有哪些事件"，而是"我监听的这个事件，到底谁会发、什么时候发"。
下表是唯一权威映射；**表里写"无"的，不要写代码去等它**。

| 事件 | 产生它的 API | 触发条件 / 备注 |
|------|--------------|------------------|
| AssetCreated | `CreateAsset`、`PublishAsset` | `PublishAsset` = 创建 + 派生版本 |
| AssetMoved | `UpdateAssetLocation`、`MoveAssetFile` | 仅当新旧**目录不同** |
| AssetRenamed | `UpdateAssetLocation`、`MoveAssetFile` | 仅当仅**文件名变化、目录不变**；载荷带 `oldFileName`/`newFileName` |
| AssetMetadataChanged | `UpdateMetadata` | `changedFields` 列出实际改动字段；无改动也发，由消费方比对 |
| AssetVersionCreated | `CreateAssetVersion`、`PublishAsset` | |
| AssetRelationshipCreated | `CreateAssetVersion` | 仅当传了 `sourceAssetId`；与版本事件**同一事务**，sequence 紧随其后 |
| AssetDeleted | **无** | 1.x 不提供删除资产的能力。文件消失用 `SetAssetFileState(Missing)`，资产身份保留 |
| AssetRestored | **无** | 同上；`SetAssetFileState(Active)` 只回到可用，不产生事件 |
| AssetHashUpdated | **无** | 1.x 没有"补算 / 修正已有资产哈希"的入口。哈希在 `AssetCreated` / `AssetVersionCreated` 的载荷里随内容身份携带 |
| FolderChanged | **无专用入口** | 需要通知时用 `PublishDomainEvent`（类型为 `DomainEvent`），语义写在 `domain` + `eventName` |
| LibraryChanged | **无专用入口** | 同上 |
| OperationStarted | `ReportOperation`（不带 `operationId`） | |
| OperationCompleted / OperationFailed | `ReportOperation`（带 `operationId`） | 由 `status` 决定发哪一个 |
| TaskCreated | `CreateTask` | |
| TaskAccepted | `AcceptTask`、`UpdateTaskStatus` | 后者推进到 Accepted 时也发 |
| TaskCompleted | `CompleteTask` | |
| TaskFailed | `FailTask` | |
| TaskCancelled | `CancelTask` | |
| DomainEvent | `PublishDomainEvent` | 通用域事件；`domain` + `eventName` 定义语义 |

> 判定「改名还是移动」由 Platform 按规范化的目录比较决定，不看调用方猜测：
> `MoveAssetFile` 的 `isRename` 传 `null`（默认）即交给平台判定，显式传值则以调用方为准。

## 4. 强类型 Payload（17 个）

| 事件 | Payload 类型 | 关键字段 |
|------|--------------|----------|
| AssetCreated | AssetCreatedPayload | asset, contentId?, operationId? |
| AssetMoved | AssetMovedPayload | oldPath, newPath, operationId? |
| AssetRenamed | AssetRenamedPayload | oldFileName, newFileName, old/newPath? |
| AssetDeleted | AssetDeletedPayload | path?, reason? |
| AssetRestored | AssetRestoredPayload | restoredPath |
| AssetMetadataChanged | AssetMetadataChangedPayload | changedFields[], fieldOwner(MetadataSource) |
| AssetHashUpdated | AssetHashUpdatedPayload | contentId, status |
| AssetVersionCreated | AssetVersionCreatedPayload | version |
| AssetRelationshipCreated | AssetRelationshipCreatedPayload | relationship |
| OperationStarted/Completed/Failed | Operation*Payload | type, assetIds?, taskId?, details?/error? |
| TaskCreated | TaskCreatedPayload | type, targetApplicationId, inputAssets |
| TaskAccepted | TaskAcceptedPayload | applicationId |
| TaskCompleted | TaskCompletedPayload | result(TaskResult) |
| TaskFailed | TaskFailedPayload | error(TaskError) |
| TaskCancelled | TaskCancelledPayload | reason? |
| FolderChanged / LibraryChanged | Folder/LibraryChangedPayload | changeKind, path?/name?, libraryId/rootPath? |

其余事件允许以 `JsonObject` 原生传递，但新增事件类型必须先在本文档登记。

## 5. 投递语义

### 5.1 写路径（生产者）

```
应用调用 API → [写事务: 投影更新 + events 追加] 提交 → 事件入库(分配 Sequence)
   → EventDispatcher 推送已订阅连接(JSON-RPC 通知 PlatformEvent) → 等待 ACK
   → ACK 推进 consumer_cursors.sequence
```

- **投影与事件同事务**：读模型（assets 表等）与事件追加在同一 SQLite 事务提交，
  保证"要么都发生要么都不发生"。
- **分配 Sequence 后才推送**：推送的事件必带 Sequence。

### 5.2 读路径（消费者）

- **推送**：`SubscribeEvents` 后 Host 通过订阅连接推送 `PlatformEvent` 通知。
- **ACK**：`AcknowledgeEvent { sequence }` 推进该应用游标（`consumer_cursors`）。
- **补拉**：断线重连或收到乱序 ACK 时，消费者可请求拉取游标之后的事件
  （`ReadForConsumerAsync(source_app, sequence > cursor)`），**至少一次**投递。

### 5.2a 在线投递失败与重试（v1.2 / ADR-014）

| 项 | 规则 |
|----|------|
| 重试次数 | 单条事件对单个订阅者最多 3 次（`EventDeliveryOptions.MaxAttempts`） |
| 退避 | 50ms 起，按 2 倍递增，单次上限 500ms |
| 失败留痕 | 重试耗尽后写 `event_delivery_failures`（事件+应用唯一），并输出到 Host 标准错误 |
| 恢复清除 | 后续投递成功即删除该行，不残留"已恢复仍显示失败" |
| 语义 | 投递失败只影响**实时性**；事件本体在 `events` 日志中，重连按游标补拉（至少一次） |
| 查询 | `GetDeliveryFailures(applicationId?)` 只读方法 |

> 不做无限重试，也不承诺 exactly-once：一次管道抖动不应放大成长时间阻塞。

### 5.3 幂等约束（消费者必须遵守）

1. 同一 `IdempotencyKey` 的破坏性动作（移动/删除/合并）不得执行两次。
2. 处理 `AssetMoved` 前核对 AssetId，若本地已在该路径 → 视为重复，跳过。
3. 若收到 `sequence <= 已ACK游标` 的事件 → 视为重复补投，跳过。
4. 乱序到达：按 Sequence 排序处理；缺口等待补齐或触发补拉，**不得跨缺口执行破坏性动作**。

## 6. LoopGuard（防循环，ADR-007）

- 每个事件可带 `causationId` 指向触发它的事件；形成因果链。
- LoopGuard 计算链签名去重：同一应用对同一因果链的第二次自动响应被拒绝。
- 典型场景：Library 收到 AssetMoved → 自动建整理任务 → Cleaner 完成 → 事件回到 Library。
  若 Library 对该事件再次自动发起同类任务，链签名命中，拦截。

## 7. 事件 Schema 版本化（ADR-010）

- 三层版本分离：`ProtocolVersion`（协议）/ `EventSchemaVersion`（payload schema）/ `DbSchemaVersion`。
- payload 只增字段不删不改；删除=新事件类型。旧消费者忽略未知字段（Extensions 保留）。
- 破坏性变更必须新版本号 + 旧版本并行支持一个主版本周期。

## 8. 测试覆盖（已实现，2026-10-29 实测）

- Unit：EventId 生成、LoopGuard 链去重、信封序列化往返。
- Integration：订阅推送/ACK/游标补拉/`GetMissedAllAsync` 断线补拉。
- EventSimulator 场景：duplicate-idempotency（同键重放）、consumer-offline（离线补拉）、
  event-loop-guard（因果链拦截）、out-of-order-ack（乱序 ACK）。

## 9. 1.1 通用领域事件（DomainEvent）

`PublishDomainEvent` 写入 `EventType.DomainEvent`，信封新增：

| 字段 | 说明 |
|------|------|
| `domain` | 事件所属域，如 `wen.audio.bus` |
| `eventName` | 稳定事件名，如 `audio-bus.device-added` |
| `subject` | 主体 `PlatformObjectRef`（可空） |
| `objects` | 其他相关对象引用（可空） |
| `schemaVersion` | 通用事件为 `1.1` |

`assetId` 可空；Audio Bus 不创建 Sound Asset。同一应用内幂等键相同 → 返回原事件
（原 `eventId`/`sequence`），不重复追加、不重复推送；幂等键按应用隔离。
LoopGuard 对 `sourceApp|eventName|subject.id` 做因果链去重。
