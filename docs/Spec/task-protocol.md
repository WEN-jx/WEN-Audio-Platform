# WEN Audio Platform 1.1 — 任务交接协议规范

> 版本：1.1.0（1.0 资产任务不变 + DomainTask）｜ 状态：已冻结（宪法第 7 部分 / ADR-011）
> 实现：`TaskManager`（`src/WEN.Audio.Tasks/`）、`TaskRecord`/`TaskStateMachine`（`src/WEN.Audio.Contracts/TasksModel.cs`）

## 1. 场景与角色

**核心场景（宪法 1.3）**：Sound Library 发现资产需要整理 → 创建任务 → Sound Cleaner 接手执行 →
报告结果 → Library 确认闭环。三方角色：

| 角色 | 职责 |
|------|------|
| 发起方 Source（如 Library） | 创建任务，提供输入资产与参数；等待/确认结果 |
| 执行方 Target（如 Cleaner） | 接单、执行、逐项报告操作、完成任务（幂等） |
| Platform Host | 任务持久化、状态机校验、事件广播、幂等键管理 |

**Platform 不擅自动文件**（宪法 1.5）：所有移动/重命名/删除由执行方完成并向 Platform 报告；
Platform 只记录位置与事件。

## 2. 任务对象 TaskRecord

| 字段 | 类型 | 说明 |
|------|------|------|
| `taskId` | string | 任务 ID |
| `type` | TaskType | OrganizeLibrary / RenameAsset / MoveAsset / HashAsset / RestoreAsset / MetadataUpdate / Custom |
| `sourceApplicationId` | string | 发起方 |
| `targetApplicationId` | string | 执行方 |
| `status` | TaskStatus | 10 态，见《状态机规范》§2 |
| `inputAssets` / `outputAssets` | AssetId[] | 输入/输出资产 |
| `parameters` | object? | 任务参数（规则、分类、保护清单） |
| `result` | TaskResult? | 结果（完成时必填） |
| `error` | TaskError? | 失败原因 |
| `correlationId` | string? | 业务关联 |
| `parentTaskId` | string? | 父任务（拆分派发） |
| `waitingReason` | string? | WaitingForUser 的人类可读原因 |

## 3. 协议方法（8 个）

### 3.1 CreateTask（发起方）

参数：`type`、`targetApplicationId`、`inputAssets[]`、`parameters?`、`correlationId?`、
`parentTaskId?`、`idempotencyKey?`。
效果：持久化（status=Created）→ 广播 TaskCreated 事件 → 返回 TaskRecord。
幂等：同 `idempotencyKey` 重复提交返回**同一任务**（参数不一致 → TASK_IDEMPOTENCY_CONFLICT）。

### 3.2 ListPendingTasks（执行方）

参数：无（Host 按调用者注册身份过滤 `targetApp = 本应用` 且 `IsClaimable`）。
返回：Created/Pending 任务列表。**轮询+事件双通道**：推荐先 ListPendingTasks 再订阅事件。

### 3.2a 授权模型（v1.2 / ADR-014）

任务只有两个参与方：**发起方**（`sourceApp`）与**执行方**（`targetApp`）。状态变更只允许参与方：

| 操作 | 允许谁 | 越权返回 |
|------|--------|----------|
| AcceptTask / UpdateTaskStatus / CompleteTask | 仅执行方 | `TASK_NOT_TARGETED_AT_YOU(-32022)` |
| FailTask | 仅执行方 | `TASK_NOT_TARGETED_AT_YOU(-32022)` |
| CancelTask | 发起方 或 执行方 | `TASK_NOT_AUTHORIZED(-32024)` |
| GetTaskResult | 参与方 | `TASK_NOT_AUTHORIZED(-32024)` |

- **发起方不能判失败**：想放弃请 `CancelTask`。失败是执行方对现实的陈述，不能由未执行方代填。
- **执行方可以取消**：拒绝执行是合法结果。
- 无 Host 特权绕过（1.1 文档中"CancelTask 由发起方 / Host 调用"的说法已作废）。
- `FailTask` / `CancelTask` 在已是目标状态时幂等返回，不报错、不追加事件。

### 3.3 AcceptTask（执行方）

校验：任务存在、`TaskNotTargetedAtYou` 拒绝非目标任务。
转换：Created/Pending → Accepted；广播 TaskAccepted。

### 3.4 UpdateTaskStatus（执行方）

参数：`status`（Running / WaitingForUser / Interrupted）、`waitingReason?`。
合法转换见状态机；非法 → TASK_STATE_ILLEGAL。
WaitingForUser 必须带 `waitingReason`（人类可读，供 UI 展示）。

### 3.5 ReportOperation（执行方，任务内执行单元）

登记操作（Intent → OperationId）→ 执行 → CompleteOperation。
`safe` 操作（Scan/Hash/Organize）与 `destructive` 操作（Move/Rename/Delete/Restore）分级：
破坏性操作要求显式确认参数（`DESTRUCTIVE_OPERATION_NOT_CONFIRMED`）。

### 3.6 CompleteTask（执行方，幂等）

参数：`taskId`、`result`（TaskResult）、`idempotencyKey`（必填）。
效果：Running → Completed（或按结果标注 IsPartial）→ 广播 TaskCompleted。
**幂等**：同键重放返回首次结果，不重复产生事件（EventSimulator 场景验证）。

TaskResult：`successCount`、`failureCount`、`skippedCount`、`changes[]`（资产位置/状态变化）、
`operationIds[]`、`errors[]`、`summary?`。`IsPartial = failureCount>0 || skippedCount>0`
（**部分完成与完成必须区分**，宪法 7.3）。

### 3.7 FailTask / CancelTask

- FailTask：Running/WaitingForUser → Failed，带 `error{code,message,assetId?,detail?}`。
  Failed 可恢复 → Recoverable → Running（保留原参数）。
- CancelTask：非终态 → Cancelled，仅发起方或 Host 管理员可取消。

## 4. 端到端时序（Library → Cleaner → Library）

```
Library                Platform Host              Cleaner
  │ CreateTask ─────────► │ persist Created           │
  │ ◄───── TaskRecord ────┤ broadcast TaskCreated ───►│ (事件订阅)
  │                       │ ◄── ListPendingTasks ─────│
  │                       │ ◄── AcceptTask ───────────│ Accepted
  │                       │ ◄── UpdateTaskStatus ─────│ Running
  │                       │ ◄── ReportOperation ──────│ 逐项操作
  │                       │ ◄── CompleteTask(key) ────│ Completed
  │ ◄──── TaskCompleted ──┤                          │
  │ 验证 changes[] 与本地库一致                        │
```

**闭环验证项**（MockLibrary 已实现 7 项一致性检查）：
任务状态终值、输入/输出资产集合、逐项 change 的 AssetId 存在性、
oldPath→newPath 与 Platform 记录一致、事件序列完整（TaskCreated→Accepted→Completed）、
幂等键重放结果一致、产物 Asset 的 SourceAssetId 正确。

## 5. 失败与异常路径

| 场景 | 协议行为 |
|------|----------|
| Cleaner 执行中崩溃 | 任务停留 Running；重新上线后 ListPendingTasks 不可见 → 发起方 CancelTask，或执行方以 Recoverable 恢复 |
| CompleteTask 重复提交（同键） | 幂等返回首次结果，不重复事件 |
| CompleteTask 重复提交（不同参数同键） | TASK_IDEMPOTENCY_CONFLICT |
| 目标不存在/未注册 | TASK_NOT_TARGETED_AT_YOU / APPLICATION_NOT_REGISTERED |
| 执行方长期不接单 | 发起方 CancelTask（带 reason） |
| 部分资产失败 | status=Completed + result.IsPartial=true，errors[] 逐项说明 |

## 6. 状态转换与错误码速查

| 方法 | 前置状态 | 后置 | 主要错误 |
|------|----------|------|----------|
| AcceptTask | Created/Pending | Accepted | -32020/-32021/-32022 |
| UpdateTaskStatus | Accepted/Running | Running/WaitingForUser/Interrupted | -32021 |
| CompleteTask | Running/WaitingForUser | Completed | -32021/-32023 |
| FailTask | Running/WaitingForUser | Failed(→Recoverable) | -32021/-32022（仅执行方） |
| CancelTask | 非终态 | Cancelled | -32021/-32024（仅参与方） |

## 7. 1.1 通用领域任务（DomainTask）

`TaskCreateRequest` 增加 `domain`、`taskName`、`inputObjects[]`、`schemaVersion?`；
`TaskRecord` 增加 `domain`、`taskName`、`inputObjects[]`、`outputObjects[]`、`schemaVersion`；
`TaskResult` 增加 `objectChanges[]`、`outputObjects[]`。

- `type=DomainTask` 时 `taskName` 必填；具体语义由任务名定义（如 `audio-bus.capture-snapshot`）。
- `inputObjects` / `outputObjects` 使用 `PlatformObjectRef`，不要求 Asset ID。
- 资产任务继续使用 `inputAssets/outputAssets/changes`；两种模型可并存。
- 状态机、目标应用校验、幂等与事件链保持不变。
- 发起方需旧 `Organize`/`AssetManagement` 能力或 `platform.task.initiate` 声明。
