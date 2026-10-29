# WEN Audio Platform 1.1 — 通用开发接口

> 适用：WEN Sound Cleaner、WEN Sound Library、WEN Audio Bus，以及未来 WEN 软件 / 第三方。
> 原则：**Platform 只做公共基础设施**；业务对象、权威数据、设备控制仍归各软件。
> 状态：协议与 Mock 链路已验证；真实 Audio Bus 接入待专项验收。

## 1. 三层模型

```
应用身份 Application
  ├─ 域 Domain（wen.audio.asset / wen.audio.bus / 未来域）
  │    └─ 对象引用 PlatformObjectRef（不复制对象）
  ├─ 能力 Capability（v1.0 枚举） + CapabilityDeclaration（v1.1 字符串）
  └─ 工具接口 IPC（JSON-RPC）
       ├─ 查询 / 资产 API（按域保留）
       ├─ 事件 Event（强类型 + DomainEvent）
       └─ 任务 Task（资产任务 + DomainTask）
```

## 2. 应用注册

```csharp
var options = new SdkOptions
{
    ApplicationId = "wen.audio-bus",
    DisplayName = "WEN Audio Bus",
    Version = "1.1.0",
    Kind = ApplicationKind.AudioBus,

    // 不申请任何 v1.0 资产能力；Audio Bus 不需要 Sound Asset ID。
    Capabilities = [],

    CapabilityDeclarations =
    [
        new() { Name = CapabilityNames.PublishEvent },
        new() { Name = CapabilityNames.TaskInitiator },
        new() { Name = CapabilityNames.AudioDeviceRead },
        new() { Name = CapabilityNames.AudioDeviceControl },
        new() { Name = CapabilityNames.AudioRoutingRead },
        new() { Name = CapabilityNames.AudioRoutingWrite },
        new() { Name = CapabilityNames.AudioSnapshotManage },
    ],

    Domains =
    [
        new DomainDeclaration
        {
            Domain = PlatformDomains.AudioBus,
            ObjectTypes =
            [
                PlatformObjectTypes.AudioDevice,
                PlatformObjectTypes.AudioSession,
                PlatformObjectTypes.AudioRouting,
                PlatformObjectTypes.AudioSnapshot,
            ],
        },
    ],
};
```

Cleaner / Library 保留原有 `Capability` 枚举即可；可选声明 `wen.audio.asset` 域和
`platform.task.initiate`，以便参与 1.1 域任务。

## 3. 对象引用

```json
{
  "domain": "wen.audio.bus",
  "type": "Device",
  "id": "wasapi:{0.0.0.00000000}.{endpoint-guid}",
  "applicationId": "wen.audio-bus",
  "displayName": "USB Headset"
}
```

| 域 | 类型示例 | Id 来源 |
|----|----------|---------|
| `wen.audio.asset` | `Asset` / `Library` / `Folder` | Platform UUIDv7 Asset ID |
| `wen.audio.bus` | `Device` / `Session` / `Routing` / `Snapshot` | Audio Bus 自己维护的设备/会话/路由/快照 ID |

**硬规则：**
- Platform 不解析 `id` 的内部格式，只做不透明引用。
- Audio Bus 不得伪造 Asset ID；资产应用不得把设备/会话写成 Asset。
- 业务对象数据仍由所属应用持有；Platform 只持久化事件/任务中的引用。

## 4. 应用发现与版本探测

```csharp
await client.ConnectAsync();

var info = await client.GetPlatformInfoAsync();
if (client.SupportsFeature(ProtocolFeatures.DomainEvents)
    && client.SupportsMethod(Methods.PublishDomainEvent))
{
    // 使用 1.1 能力
}

var apps = await client.ListApplicationsAsync();
var bus = apps.Single(a => a.Kind == ApplicationKind.AudioBus);
var busDomain = bus.Domains.Single(d => d.Domain == PlatformDomains.AudioBus);
```

兼容规则：主版本相同且客户端版本 ≥ `MinClientProtocolVersion`。1.0 客户端连接 1.1 Host
仍工作；1.0 Host 不认识的方法不会被 1.1 SDK 自动调用。

## 5. 领域事件

```csharp
var published = await client.PublishDomainEventAsync(new DomainEventPublishRequest
{
    Domain = PlatformDomains.AudioBus,
    EventName = "audio-bus.device-added",
    Subject = new PlatformObjectRef
    {
        Domain = PlatformDomains.AudioBus,
        Type = PlatformObjectTypes.AudioDevice,
        Id = deviceId,
        ApplicationId = "wen.audio-bus",
        DisplayName = "USB Headset",
    },
    Objects =
    [
        new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioSession,
            Id = sessionId,
        },
    ],
    Payload = new JsonObject
    {
        ["friendlyName"] = "USB Headset",
        ["state"] = "active",
    },
    IdempotencyKey = $"device-added:{deviceId}",
});
```

事件信封：`eventType = "DomainEvent"`，`domain`、`eventName`、`subject`、`objects`、`schemaVersion = "1.1"`。
订阅端使用 `SubscribeEventsAsync`；按 `domain` / `eventName` / `subject.id` 过滤。
同一应用内同一幂等键重复发布返回原 `eventId` 与 `sequence`，不重复推送；幂等键按应用隔离。

## 6. 领域任务

```csharp
var task = await client.CreateDomainTaskAsync(
    targetApplicationId: "wen.audio-bus",
    taskName: "audio-bus.capture-snapshot",
    domain: PlatformDomains.AudioBus,
    inputObjects:
    [
        new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioRouting,
            Id = routingId,
        },
    ],
    parameters: new JsonObject { ["name"] = "Podcast Snapshot" },
    idempotencyKey: $"snapshot:{routingId}");
```

执行方：`ListPendingTasksAsync` → `AcceptTaskAsync` → `UpdateTaskStatusAsync(Running)` →
`CompleteTaskAsync`，结果使用：

```csharp
new TaskResult
{
    SuccessCount = 1,
    FailureCount = 0,
    SkippedCount = 0,
    ObjectChanges =
    [
        new TaskObjectChange
        {
            Object = snapshotRef,
            ChangeKind = "created",
            After = new JsonObject { ["name"] = "Podcast Snapshot" },
        },
    ],
    OutputObjects = [snapshotRef],
}
```

资产任务继续使用 `InputAssets` / `OutputAssets` / `Changes`；两种模型可并存，互不强制转换。

## 7. 权限与边界

| 操作 | 授权 |
|------|------|
| `CreateTask` | 旧 `Organize` / `AssetManagement`，或声明 `platform.task.initiate` |
| `PublishDomainEvent` | 声明 `platform.event.publish` |
| 领域控制（未来方法） | 对应 `audio.device.control` / `audio.routing.write` 等声明 |
| 资产读/写 | 继续按 v1.0 枚举能力 |

- 能力声明只表示“允许调用”，不表示已实现或已通过真实设备验收。
- Platform 不可用时，各软件必须保留本地基本功能；不得把启动/核心操作硬依赖 Platform。
- Platform 不删除、不移动用户音频素材；不替 Audio Bus 修改设备/路由状态。

## 8. 当前验证状态

| 项 | 状态 |
|----|------|
| 协议/契约/DB v2 迁移 | 已实现，xUnit 覆盖 |
| MockAudioBus（领域事件 + 领域任务 + 无 Asset ID） | 已通过（Mock） |
| 真实 WEN Audio Bus 接入 | **待专项验收** |
| 真实设备/会话/路由控制 | **不在 Platform 实现范围** |

Mock 通过不等于真实接入；真实 Audio Bus 必须单独验收注册、事件、任务、断线重连和权限边界。
