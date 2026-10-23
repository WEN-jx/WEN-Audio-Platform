# WEN Audio Platform 1.0 — 状态机规范

> 版本：1.0.0 ｜ 状态：已冻结
> 实现：`AssetState`/`TaskStatus`/`HashStatus`/`OperationStatus`（Enums.cs）、`TaskStateMachine`（TasksModel.cs）

## 1. 资产状态机 AssetState（宪法 4.5）

| 态 | 值 | 语义 | 进入条件 |
|----|----|------|----------|
| Available | 0 | 至少一个位置已验证存在 | 创建时默认 |
| Missing | 1 | 所有已知位置均不存在（未确认删除） | 全量验证失败且卷在线 |
| Moved | 2 | 位置已更新为新路径 | UpdateAssetLocation 成功后 |
| PendingVerification | 3 | 路径/内容匹配不确定，禁止错误合并（宪法 4.1） | 冲突检测：多来源不一致或内容哈希待核 |
| Deleted | 4 | 经授权、可追溯的删除记录（非物理文件必然消失） | 删除任务/操作经确认后 |
| Restored | 5 | 已恢复 | 恢复任务完成后 |
| Unindexed | 6 | 已知存在但未建立完整索引 | 引用到未扫描资产 |
| OfflineVolume | 7 | 所在卷当前离线（**硬盘未连接不得判 Deleted**） | location 验证时卷不在线 |
| Conflict | 8 | 多个来源给出不一致信息，需应用/人工裁决 | 事件冲突或关系冲突 |

### 1.1 资产状态转换表

```
                     ┌────────────────────────────────────────────┐
                     │                                            │
  Created ──► Available ──► Moved ──► Available                    │
                  │  ▲        │                                   │
                  │  │        └──► OfflineVolume ──┐               │
                  ▼  │                             │               │
               Missing ◄─────────── (位置恢复) ────┘               │
                  │                                                │
                  ├──► Unindexed ──► Available                     │
                  │                                                │
                  ├──► PendingVerification ──► Available/Moved     │
                  │                                                │
                  └──► Deleted（经授权+可追溯，不可逆）              │
                     Restored ◄── 恢复任务 ── Deleted               │
  Conflict ◄── 任何态的冲突检测；Conflict ──► 裁决后回到确定态        │
```

| 转换 | 触发 | 撤销条件 |
|------|------|----------|
| Available → Moved | UpdateAssetLocation（移动/重命名，Asset ID 不变） | — |
| Available → Missing | 验证：所有位置不存在、卷在线 | 位置恢复 → Available |
| Available → OfflineVolume | 验证：卷不在线 | 卷上线 → Available |
| Available → Deleted | 经授权的删除操作（带确认） | 仅 Restored 可回到可用 |
| Deleted → Restored | 恢复任务完成 | Restored 为可用态 |
| 任意 → PendingVerification | 路径/内容不确定 | 验证完成 → 确定态 |
| 任意 → Conflict | 来源信息不一致 | 人工/应用裁决 |
| 任意 → Unindexed | 外部引用未索引资产 | 建立索引 → Available |

**禁止**：Missing/Deleted 状态下直接改判内容合并（宪法 4.1：宁可拒绝，不可错误合并）。
**禁止**：卷离线时判 Deleted（不得猜测删除）。

## 2. 任务状态机 TaskStatus（宪法 7.2）

10 态合法转换表（`TaskStateMachine.Legal`，实现同名单测覆盖）：

| 从 | 允许到 |
|----|--------|
| Created (0) | Pending, Accepted, Cancelled（Created/Pending 均可接手，见 §2 规则 3） |
| Pending (1) | Accepted, Cancelled |
| Accepted (2) | Running, WaitingForUser, Cancelled |
| Running (3) | Completed, Failed, WaitingForUser, Cancelled, Interrupted |
| WaitingForUser (7) | Running, Cancelled, Failed |
| Interrupted (8) | Running, Failed, Recoverable, Cancelled |
| Recoverable (9) | Running, Failed, Cancelled |
| Completed (4) | （终态） |
| Failed (5) | Recoverable |
| Cancelled (6) | （终态） |

规则：
1. **同状态重放**：非终态允许重复提交同一状态（幂等重放）；终态（Completed/Failed/Cancelled）不再前进。
2. **可接手**：`IsClaimable` = Created 或 Pending（ListPendingTasks 的筛选基础）。
3. **失败可恢复**：Failed → Recoverable → Running，保留原始输入参数。
4. 非法转换返回 `TASK_STATE_ILLEGAL`（-32021），data 带 from/to。

```
Created ──► Pending ──► Accepted ──► Running ──┬──► Completed
   │  │       （Created 也可直接 Accepted：      │
   │  └──────────── 可接手态立即领取）            ├──► Failed ──► Recoverable ──► Running
   │            │            │                  ├──► WaitingForUser ──► Running
   └── Cancelled┘            │                  ├──► Interrupted ──► Running / Recoverable
                            └── Cancelled       └──► Cancelled
```

## 3. 哈希状态机 HashStatus

`Pending(0) → Computing(1) → Computed(2)`；`Computing → Failed(3)`；`Failed → Pending`（重试）。
**唯一约束**：仅 `Computed` 的 hash 可生成 `contentId` 并作为去重依据（宪法 4.2）。

## 4. 位置状态机 LocationState

`Active(0) → Stale(1)`（长期未验证）/`→ OfflineVolume(2)`（卷离线）；Stale/OfflineVolume 验证通过后回 `Active`。
至少一个 Active 位置 ⇔ 资产可判 Available（宪法 4.5）。

## 5. 操作状态机 OperationStatus

`Started(0) → Completed(1)` / `Failed(2)` / `Aborted(3)`。
操作是任务之下的执行单元（宪法 6.4：意图登记 → 执行 → 验证 → 提交 → 事件）。

## 6. 连接状态机 ConnectionState（UI 规范用，宪法第十二部分）

`Disconnected(0) → Connecting(1) → Connected(2)`；Connected → `Reconnecting(3)` → Connected；
连接不可恢复 → `Unavailable(4)`。UI 必须按状态显示对应提示，禁止静默失败。
