# WEN Audio Bus 接入 WEN Audio Platform — 接入规范（历史基线 1.1；现状见文首）

> 对象：WEN Audio Bus ｜ Platform：1.1（additive，1.0 兼容）
> 定位：Platform 提供身份、事件、任务、权限、版本；Audio Bus 是设备/会话/路由/快照的业务权威。

---

## 现状对照（2026-12-04，以代码为准）

本文写于协议 1.1。以下是**已经变了**的部分，正文相应位置请对照阅读：

1. **注册类型**：`Kind` 已从 `"Tool"`(6) 改为 `"AudioBus"`(7)。Host 按类型查找"谁是音频设备/会话权威"
   时依赖这个值；填错会被 `ListApplications` 过滤掉。
2. **协议版本**：客户端上报 `1.4`（本文写 1.1）。注册报文新增 `protocolVersion` 与
   `capabilityDeclarations`，后者声明 `platform.capability.verify`。
3. **方法白名单**：从 5 个增加到 **6 个**，新增 `ReportPluginProbe`。
4. **新增：插件探测上报**。隔离试加载结束后上报 `(cid, name, load, audioProcessed, notes)`；
   `load` 取值 `NotAttempted|Loaded|Failed|CrashedHost`。`Loaded` 会把该插件的 `host-load`
   从 `Discovered` 提升到 `Invocable`。调用是 fire-and-forget，不阻塞音频与 UI 线程；
   未声明 `platform.capability.verify` 会被 `CAPABILITY_DENIED(-32003)` 拒绝。
5. **验收口径**：Stage 6 为 28 通过 / 0 失败 / 2 阻塞（阻塞项需先退出正在运行的产品实例）。

完整基线见 `handoff/README.md`。


## 1. 职责边界

| 职责 | Audio Bus | Platform |
|------|-----------|----------|
| WASAPI/ASIO 设备枚举、会话、路由、快照 | **权威** | 不实现、不代理 |
| 设备/会话/路由/快照 ID | **权威** | 只保存 `PlatformObjectRef` |
| 应用注册、能力、域声明 | 上报 | 持久化 + 发现 |
| 领域事件广播 | 发布 | 追加事件日志 + 推送/补拉 |
| 跨应用任务交接 | 发起/执行 | 状态机 + 幂等 + 审计 |
| 用户音频素材 | 不接触 | 不接触 |

**禁止**：为了接入 Platform 把 Audio Bus 对象伪造成 Sound Asset；Platform 也不得把 Audio Bus
设备/会话映射成 Asset。

## 2. 注册

```csharp
var options = new SdkOptions
{
    ApplicationId = "wen.audio-bus",
    DisplayName = "WEN Audio Bus",
    Version = "1.1.0",
    Kind = ApplicationKind.AudioBus,
    Capabilities = [],
    CapabilityDeclarations =
    [
        new() { Name = CapabilityNames.PublishEvent },
        new() { Name = CapabilityNames.TaskInitiator },
        new() { Name = CapabilityNames.TaskExecutor },
        new() { Name = CapabilityNames.AudioDeviceRead },
        new() { Name = CapabilityNames.AudioDeviceControl },
        new() { Name = CapabilityNames.AudioSessionRead },
        new() { Name = CapabilityNames.AudioSessionControl },
        new() { Name = CapabilityNames.AudioRoutingRead },
        new() { Name = CapabilityNames.AudioRoutingWrite },
        new() { Name = CapabilityNames.AudioSnapshotRead },
        new() { Name = CapabilityNames.AudioSnapshotManage },
    ],
    Domains =
    [
        new()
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
    AutoStartHost = true,
    HostExecutablePath = hostExe,
};
```

## 3. 启动流程

1. `ConnectAsync()`；失败时不得阻塞 Audio Bus 本地功能。
2. `GetPlatformInfoAsync()`；确认 `ProtocolVersion` 主版本为 1，且
   `SupportsFeature("domain-events")` / `SupportsFeature("domain-tasks")`。
3. `ListApplicationsAsync()`；发现 Library / Cleaner 是否在线及其域。
4. `SubscribeEventsAsync()`；本地按 `domain/eventName/subject.id` 过滤，避免事件风暴。
5. 业务变化时 `PublishDomainEventAsync()`；需要跨应用操作时 `CreateDomainTaskAsync()`。
6. 断线：SDK 自动重连 + 按已 ACK 游标补拉；补拉必须幂等处理。

## 4. 事件命名

建议 `<domain-prefix>.<object>.<past-tense-verb>`：

| EventName | Subject Type | Payload 示例 |
|-----------|--------------|--------------|
| `audio-bus.device-added` | `Device` | `{ friendlyName, state, sampleRate }` |
| `audio-bus.device-removed` | `Device` | `{ reason }` |
| `audio-bus.session-started` | `Session` | `{ processName, pid, deviceId }` |
| `audio-bus.routing-changed` | `Routing` | `{ before, after }` |
| `audio-bus.snapshot-created` | `Snapshot` | `{ name, path }` |

事件只描述已发生的事实；控制命令走任务，不把“请执行”伪装成事件。

## 5. 任务

| TaskName | 输入 | 输出 |
|----------|------|------|
| `audio-bus.apply-routing` | `Routing` | `Routing` |
| `audio-bus.capture-snapshot` | `Routing` 或 `Session` | `Snapshot` |
| `audio-bus.restore-snapshot` | `Snapshot` | `Routing` |

- 发起方必须声明 `platform.task.initiate`（或旧资产能力）。
- 执行方只接受 `TargetApplicationId == 自己的 ApplicationId` 的任务。
- 结果用 `TaskResult.OutputObjects` / `ObjectChanges`，不填 `OutputAssets`。
- 任务完成/失败必须有终态；不得长期停留在 Running。

## 6. 权限与安全

- 管道 ACL 限当前 Windows 用户；Host 单实例。
- 设备控制属于高风险能力：`audio.device.control` / `audio.routing.write` 等声明必须在 UI 中可见，
  并由 Audio Bus 自己做二次确认；Platform 只做调用授权，不做设备策略。
- 不接受来自未注册应用的任务/事件；不把令牌写入日志。
- Platform 不可用时，Audio Bus 必须仍能本地控制设备。

## 7. 验收清单（真实接入）

- [ ] Audio Bus 以 `ApplicationKind.AudioBus` 注册，`Capabilities` 为空也能工作。
- [ ] `ListApplications` 能看到 `wen.audio.bus` 域和对象类型。
- [ ] 设备上线/下线事件可被 Library 订阅并收到；无 Asset ID。
- [ ] 同一事件幂等键重复发布不产生第二条事件。
- [ ] Library 发起 `audio-bus.capture-snapshot` 任务，Audio Bus 接受并完成。
- [ ] 断线重连后补拉不丢事件、不重复执行副作用。
- [ ] 未声明 `platform.event.publish` 的应用发布事件被拒绝。
- [ ] 非目标应用接受任务被拒绝。
- [ ] Platform 停止时 Audio Bus 本地功能仍可用。

当前状态：**MockAudioBus 通过；以上真实接入项待 Audio Bus 项目专项验收。**
