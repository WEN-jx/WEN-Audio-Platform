# WEN Audio Platform 1.1 — 通用开发接口交付报告

> 日期：2026-10-23 ｜ 版本：1.1.0 ｜ 协议：1.1（additive，1.0 兼容）
> 范围：通用开发接口（契约 / IPC / 事件 / 任务 / 权限 / 版本 / SDK / 测试）
> 结论：**协议与 Mock 链路已验证；真实 Audio Bus 接入仍待专项验收。**

## 1. 交付目标

在现有 Platform 1.0 上做增量通用化，使 Cleaner、Library、Audio Bus 共用一套公共基础设施：

- 应用身份（`ApplicationKind.AudioBus`）
- 域声明（`wen.audio.asset` / `wen.audio.bus`）
- 可扩展能力声明（字符串）与 v1.0 枚举能力并存
- 跨域对象引用（`PlatformObjectRef`），不复制业务对象
- 通用领域事件（`PublishDomainEvent`，不要求 Asset ID）
- 通用领域任务（`TaskType.DomainTask`，`inputObjects/outputObjects`）
- 版本/特性探测（`ProtocolVersion=1.1`、`MinClientProtocolVersion=1.0`、`ProtocolFeatures`）
- C# SDK 强类型封装 + `InvokeAsync<T>` 逃生舱

未做：应用间直连 RPC、Platform 接管设备控制、把 Audio Bus 对象映射成 Asset、重写 1.0 资产 API。

## 2. 关键实现

| 层 | 文件 | 内容 |
|----|------|------|
| Contracts | `src/WEN.Audio.Contracts/UniversalModel.cs` | 版本/特性/域/对象引用/能力声明/领域事件/任务对象变更 |
| Contracts | `PlatformModel.cs` | 注册上报 `protocolVersion/domains/capabilityDeclarations`；发现返回协议特性 |
| Contracts | `EventsModel.cs` | 信封增加 `domain/eventName/subject/objects` |
| Contracts | `TasksModel.cs` | DomainTask、`inputObjects/outputObjects/objectChanges` |
| Contracts | `Enums.cs` | `AudioBus=7`、`DomainTask=100`、`DomainEvent=100` |
| Storage | `Migrations.cs` / `Stores.cs` | DB v2：`applications.document`；旧行回退读取 |
| Security | `Security.cs` | 枚举能力 + 字符串声明 OR 授权 |
| Events | `Events.cs` / `EventStore.cs` | 通用事件工厂、LoopGuard、幂等读取 |
| Tasks | `TaskManager.cs` | DomainTask 校验/持久化/结果输出 |
| Protocol | `PlatformServices.cs` / `ProtocolHandler.cs` | `PublishDomainEvent`、`ListApplications`、特性返回 |
| SDK | `PlatformClient.cs` / `SdkOptions.cs` | 域/声明注册、领域事件/任务、版本探测、通用调用 |

## 3. 兼容性

- 1.0 方法、能力枚举值、Asset ID / Content ID、既有事件类型值不变。
- 1.0 客户端连接 1.1 Host 仍兼容；新方法需先探测。
- 新枚举值使用未占用的 100 / 7，不覆盖旧值。
- DB v2 只新增列；旧 `applications` 行在 `document` 为 NULL 时回退 `capabilities` 列。
- 资产任务继续使用 `inputAssets/outputAssets/changes`；不强制转换。

## 4. 测试结果

### 4.1 全量 xUnit

```text
Contract          10 passed
Migration          5 passed
Recovery           3 passed
Concurrency        2 passed
Security           6 passed
Unit              58 passed
Compatibility      5 passed
Performance        3 passed
Integration       14 passed
--------------------------------
Total            106 passed, 0 failed
```

构建：**0 警告 / 0 错误**。

新增覆盖：
- `tests/Integration/UniversalInterfaceTests.cs`：AudioBus 注册/发现、领域事件幂等与投递、DomainTask 全链路（无 Asset ID）。
- `tests/Contract/ContractTests.cs`：DomainEvent / DomainTask 线格式。
- `tests/Security/SecurityTests.cs`：字符串能力声明授权与拒绝。
- `tests/Unit/StorageTests.cs`：应用文档持久化 + v1 旧行回退。
- `tests/Migration` / `tests/Recovery`：DB v2 迁移数量与失败回滚断言。

### 4.2 TestRunner all（真实 Host + 真实 SQLite + 真实命名管道）

```text
MockLibrary       exit=0   (资产链路 / 7 项一致性检查)
MockCleaner       exit=0   (任务执行)
EventSimulator    exit=0   (幂等/离线/循环/乱序 ACK)
ThirdPartyClient  exit=0   (第三方只读与权限边界)
MockAudioBus      exit=0   (领域事件 + 领域任务 + 无 Sound Asset ID)
```

MockAudioBus 关键检查（全部 PASS）：
- 注册为 `ApplicationKind.AudioBus`，`Capabilities = []`；
- 声明 `wen.audio.bus` 域与设备/会话/路由/快照类型；
- `audio-bus.device-added` 事件发布、订阅端接收、同幂等键不重复；
- `audio-bus.capture-snapshot` DomainTask 创建/接受/运行/完成；
- 任务结果使用 `objectChanges` / `outputObjects`，无 `inputAssets/outputAssets`。

报告：`reports/test-run-report.md`、`reports/mockaudiobus-report.json`。

## 5. 验收状态

| 项 | 状态 |
|----|------|
| 契约 / SDK / Host 通用接口 | ✅ 已实现 |
| xUnit 全量 | ✅ 106/106 |
| MockAudioBus（Mock） | ✅ 全部 PASS |
| Cleaner / Library 回归 | ✅ 既有 Mock 链路 PASS |
| 真实 WEN Audio Bus 接入 | ⏳ **待专项验收** |
| 真实设备/会话/路由控制 | ⏳ 不属于 Platform 实现范围 |

**不虚报声明：** 本报告中的 Audio Bus 仅指平台内的 Mock 客户端；没有真实 Audio Bus 进程、
真实 WASAPI/ASIO 设备控制或真实用户库参与验收。

## 6. 后续真实接入清单

1. Audio Bus 以 `wen.audio-bus` 真实应用 ID 注册，核对域/能力声明。
2. 真实设备上线/下线事件由 Library 订阅并确认无 Asset ID。
3. Library 发起 `audio-bus.capture-snapshot`，Audio Bus 真实执行快照并返回对象变更。
4. 断线重连补拉、重复事件、非目标应用任务、未声明能力发布事件的负向验收。
5. Platform 停止时 Audio Bus 本地控制仍可用。

接入规范：`handoff/AudioBus_Integration_Spec.md`；通用协议：`docs/Spec/universal-interface.md`；
决策：`docs/ADR/ADR-011-universal-domain-interface.md`。
