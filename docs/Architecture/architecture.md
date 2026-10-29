# WEN Audio Platform 系统架构（1.0 基线 + 1.1 通用接口 + 1.2 文件身份与可靠性）

**版本：** 1.2（1.0 资产域 + 1.1 通用域 + 1.2 文件身份/授权/投递可靠性）｜ **日期：** 2026-10-29

> 1.2 增量（详见 ADR-012/013/014）：
> 1. `Contracts` 增加 `FileId` / `LocationId` / `AssetFileRecord`；
> 2. `Storage` 增加 `asset_file_map`、`event_delivery_failures` 两表与迁移前备份；
> 3. `Tasks` 的任务状态变更改为参与方授权（发起方/执行方），越权返回 `TASK_NOT_AUTHORIZED`；
> 4. `Events` 派发增加有限重试与失败记录，`GetDeliveryFailures` 可查。

---

## 1. 总体架构图

```
┌──────────────────────────────────────────────────────────────────────┐
│                        Windows 本地单机                               │
│                                                                      │
│  ┌───────────────┐   JSON-RPC     ┌──────────────────────────────┐  │
│  │ WEN Sound     │◄──────────────►│  WEN Audio Platform Host     │  │
│  │ Cleaner (WPF) │   over Named   │  （无 UI 进程，按需拉起）      │  │
│  └───────┬───────┘   Pipe .v1     │                              │  │
│          │ SDK                    │  ┌────────────────────────┐  │  │
│  ┌───────┴───────┐                │  │ WEN.Audio.Contracts   │  │  │
│  │ WEN Sound     │◄──────────────►│  │ （模型/Schema/错误码） │  │  │
│  │ Library       │                │  └────────────────────────┘  │  │
│  └───────┬───────┘                │  ┌────────────────────────┐  │  │
│          │ SDK                    │  │ WEN.Audio.Security     │  │  │
│  ┌───────┴───────┐                │  │ （注册/令牌/能力/ACL）  │  │  │
│  │ 未来: AAX /   │◄──────────────►│  └────────────────────────┘  │  │
│  │ DAW / 剪映 /  │                │  ┌────────────────────────┐  │  │
│  │ 第三方应用     │                │  │ WEN.Audio.Events       │  │  │
│  └───────────────┘                │  │ （日志/派发/幂等/ACK）  │  │  │
│                                   │  └────────────────────────┘  │  │
│                                   │  ┌────────────────────────┐  │  │
│                                   │  │ WEN.Audio.Tasks        │  │  │
│                                   │  │ （任务状态机/交接）      │  │  │
│                                   │  └────────────────────────┘  │  │
│                                   │  ┌────────────────────────┐  │  │
│                                   │  │ WEN.Audio.Storage      │  │  │
│                                   │  │ （SQLite WAL/迁移/备份）│  │  │
│                                   │  └────────────────────────┘  │  │
│                                   └───────────┬──────────────────┘  │
│                                               │                     │
│                                  %LOCALAPPDATA%\WEN Audio Platform\ │
│                                  platform.db（事件日志+投影）        │
│                                  platform.db-wal / logs / backups   │
└──────────────────────────────────────────────────────────────────────┘
         │ 物理文件系统（音频资产原样存在，Platform 不碰）
         ▼
   E:\...\音效库目录（多硬盘/多库，自由组织）
```

**关键边界：**
- 应用之间**从不直接通信**，也从不直连 platform.db——一切经 Host 的 JSON-RPC API + 事件流。
- Host 是**唯一数据库写入者**（单写入者串行队列）。
- 物理音频文件只由 Cleaner（或拥有明确授权的应用）执行操作；Platform 只记录身份、状态、事件、任务。

## 2. 模块依赖图

```
WEN.Audio.Contracts  ←（无依赖，纯契约：记录类型/Schema 定义/枚举/错误码）
        ▲
        │ 被以下全部依赖
┌───────┴──────────┬──────────────┬───────────────┬──────────────┐
│ WEN.Audio.       │ WEN.Audio.   │ WEN.Audio.    │ WEN.Audio.   │
│ Storage          │ Security     │ Events        │ Tasks        │
│ (SQLite)         │ (注册/令牌)   │ (日志/派发)    │ (状态机)      │
└───────┬──────────┴──────┬───────┴───────┬───────┴──────┬───────┘
        └─────────────────┴───────────────┴──────────────┘
                              ▲
                   WEN.Audio.Protocol（Named Pipe 服务器 + JSON-RPC 帧）
                              ▲
                   WEN.Audio.Platform（Host 组装 + 启动/退出策略）
                              ▲
                   WEN.Audio.SDK（客户端：连接/重连/API/事件订阅）

tools/*（EventSimulator/MockCleaner/MockLibrary/ThirdPartyClient/TestRunner）
    └── 只依赖 SDK（+ Contracts），不接触 Host 内部
```

依赖规则（编译级护栏，测试断言）：
- Contracts 不得引用 Storage/Protocol/Security/Events/Tasks 中任何一层。
- SDK 不得引用 Storage（客户端不能直连数据库）。
- Host 内部层间只允许：Events/Security/Tasks → Storage；Protocol → Security/Events/Tasks；Platform → 全部。

## 3. 核心数据流

### 3.1 写操作路径（所有变更）
```
应用 --JSON-RPC--> Protocol 帧解析 --> Security 鉴权
   --> Tasks/Security/Events 业务处理 --> Storage 单写入者事务
   --> ① 投影表落库 ② events 表追加（同一事务！）
   --> 提交 --> 事件推送给在线消费者（ACK 记录 ConsumerCursor）
```
**同一事务内提交投影 + 事件 = 崩溃恢复的原子边界**（ADR-005）。

### 3.2 事件消费路径
```
消费者连接 --SubscribeEvents(cursor?)--> Host
Host --> 推送 [Sequence > cursor] 的事件（至少一次）
消费者 --AcknowledgeEvent(sequence)--> Host 记录 ConsumerCursor
消费者崩溃重启 --> 携带 cursor 重连 --> 从断点续传（不丢）
```

### 3.3 离线恢复路径
```
消费者离线期间事件累积于 events 表 --> 消费者重连 --> 从 cursor 批量补推
--> 缺口 Sequence 等待/重试 --> 消费者幂等去重（IdempotencyKey）
```

## 4. 双向任务流程图（1.0 核心业务案例）

```
 Library                       Platform Host                    Cleaner
   │                                  │                            │
   │ 1. 扫描新库，CreateAsset/         │                            │
   │    CreateAssetVersion（建立身份）   │                            │
   ├─────────────────────────────────►│ events: AssetCreated        │
   │                                  │                            │
   │ 2. 用户确认+重命名 UpdateMetadata  │                            │
   │    + RenameAsset(受控)            │                            │
   ├─────────────────────────────────►│ events: AssetRenamed       │
   │                                  │────────通知────────────────►│ 更新索引
   │                                  │                            │
   │ 3. CreateTask(Organize,           │                            │
   │    InputAssets=[...], 规则/参数)  │                            │
   ├─────────────────────────────────►│ TaskCreated → Pending      │
   │                                  │────推送任务────────────────►│
   │                                  │                            │ 4. AcceptTask
   │                                  │◄──── TaskAccepted ──────────┤
   │                                  │                            │ 执行物理整理
   │                                  │                            │ （每步 Operation 登记）
   │                                  │◄──── ReportOperation / ────┤
   │                                  │      UpdateTaskStatus      │
   │                                  │                            │
   │                                  │◄──── CompleteTask(结果) ───┤
   │                                  │ Task → Completed           │
   │                                  │ events: AssetMoved×N       │
   │◄────── 任务结果事件推送 ───────────┤                            │
   │ 5. 自动更新路径/关系/历史          │                            │
   │    （用户元数据保留）              │                            │
   │                                  │                            │
   │ 6. 一致性验证：两边 AssetID 一致、  │                            │
   │    路径一致、事件已 ACK            │                            │
```

任务状态机合法转换：
```
Created → Pending → Accepted → Running → Completed
                  │           ├→ Failed
                  │           ├→ Cancelled
                  └→ WaitingForUser ─→ Running / Cancelled
Running → Interrupted → Running（恢复）/ Failed
```
详见 docs/Tasks/task-protocol.md。

## 5. 安全边界

```
┌─────────────────────────────────────────────┐
│ 信任边界 1：进程（同一用户会话）               │
│  - PipeSecurity DACL 仅授权当前用户 SID       │
│  - 非授权进程连不上管道（内核层拒绝）           │
├─────────────────────────────────────────────┤
│ 信任边界 2：应用身份                           │
│  - RegisterApplication(appId, cert/声明)      │
│  - 每连接令牌 token（进程生命周期）             │
│  - 能力 Capability 决定可调方法集              │
│    （无 Organize 能力的应用不能创建整理任务）    │
├─────────────────────────────────────────────┤
│ 信任边界 3：操作授权                           │
│  - 破坏性操作（批量删/移/改名/覆盖）            │
│    需 Platform 侧 Scope 授权 + 宿主应用用户确认 │
│  - Platform 永不自行执行物理操作                │
├─────────────────────────────────────────────┤
│ 信任边界 4：数据隔离                           │
│  - Platform 库 vs Cleaner 库 vs Library 库     │
│    物理分离；无跨库直连                        │
└─────────────────────────────────────────────┘
```

详见 docs/Security/security-model.md。

## 6. 部署视图

| 组件 | 形态 | 位置 |
|---|---|---|
| Platform Host | 无 UI 控制台进程，按需拉起，空闲 5 分钟自退 | 随 Cleaner/Library 安装目录或独立 |
| platform.db | SQLite（WAL） | `%LOCALAPPDATA%\WEN Audio Platform\` |
| Cleaner SDK 接入 | NuGet/直接引用 WEN.Audio.SDK.dll | Cleaner 安装目录 |
| Library | 基于 SDK 从零建设 | — |
| 未来 AAX/剪映 | 经 SDK 或第三方语言客户端 | — |

## 7. 1.1 通用域接口（Audio Bus / 未来应用）

1.0 的资产域模型保持不变；1.1 在其上增加一层**域无关**的公共协议：

```
┌──────────────────────────────────────────────────────────────────┐
│                    WEN Audio Platform Host 1.1                    │
│  应用注册 / 域声明 / 能力声明 / 对象引用 / 领域事件 / 领域任务      │
│  资产 API（wen.audio.asset）  ← 1.0 兼容，不改变 Asset ID 语义     │
└───────────────┬───────────────────────┬──────────────────────────┘
                │                       │
      ┌─────────┴─────────┐   ┌─────────┴─────────┐   ┌──────────────┐
      │ Cleaner           │   │ Library           │   │ Audio Bus    │
      │ wen.audio.asset   │   │ wen.audio.asset   │   │ wen.audio.bus│
      │ Asset ID          │   │ Asset ID          │   │ Device/Session│
      └───────────────────┘   └───────────────────┘   │ Routing/Snapshot│
                                                      └──────────────┘
```

- **域是身份边界**：`PlatformObjectRef { domain, type, id, ... }` 只做不透明引用。
- **事件**：`EventType.DomainEvent` + `domain/eventName/subject/objects`，不要求 `assetId`。
- **任务**：`TaskType.DomainTask` + `taskName/inputObjects/outputObjects/objectChanges`，不要求 `inputAssets`。
- **能力**：v1.0 枚举 + v1.1 字符串声明；授权按“或”合并。
- **版本**：`ProtocolVersion=1.1`，`MinClientProtocolVersion=1.0`；`GetPlatformInfo.ProtocolFeatures` 探测。
- **持久化**：DB v2 仅新增 `applications.document`；事件/任务文档向后兼容。

跨应用协作仍只走 Host 的 Task / Event 链路，不新增应用间直连 RPC。Platform 不可用时，
各应用保留本地功能；平台不接管设备控制、不复制 Audio Bus 业务数据、不移动用户素材。

详细协议：`docs/Spec/universal-interface.md`；决策：`docs/ADR/ADR-011-universal-domain-interface.md`。
