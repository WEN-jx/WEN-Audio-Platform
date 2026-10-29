# ADR-011：通用域接口（Platform 1.1）

**状态：** 已接受（2026-10-23）
**决策类型：** 协议/契约/兼容性

## 问题

Platform 1.0 的公共模型以音频**资产域**为中心：`EventEnvelope.AssetId`、`TaskRecord.InputAssets`、
`TaskType` 与 `ApplicationKind` 都默认接入方是 Cleaner / Library。WEN Audio Bus 的设备、会话、
路由、快照有自己的身份体系，强行映射为 Sound Asset ID 会污染两个域，并让第四、第五个软件重复改造。

平台需要一套**不接管业务数据**的通用开发接口，同时保持 1.0 客户端兼容。

## 候选方案

- A. 把 Audio Bus 对象全部包装成 Asset —— 违反域边界，Asset ID 语义被稀释。
- B. 为每个软件复制一套协议（BusProtocol、LibraryProtocol...）—— 形成多套 Host/授权/事件，违背单 Host。
- C. 在 1.0 协议上做**增量通用层**：应用身份 + 域声明 + 能力声明 + 对象引用 + 领域事件/任务 —— 保留既有资产 API。
- D. 立即重写 2.0 不兼容协议 —— 破坏 Cleaner / Library 现有接入，收益不足。

## 决定

**选 C：Protocol 1.1，additive。**

1. **协议版本**：`ProtocolVersion = "1.1"`，`MinClientProtocolVersion = "1.0"`。
   1.0 客户端继续使用既有方法；新方法/字段通过 `GetPlatformInfo.SupportedMethods` 和
   `ProtocolFeatures` 探测，不做静默降级。
2. **应用身份**：新增 `ApplicationKind.AudioBus = 7`；应用注册可上报 `protocolVersion`、
   `domains[]`、`capabilityDeclarations[]`。完整注册文档持久化到 `applications.document`（DB v2）。
3. **域**：`DomainDeclaration { domain, objectTypes[], version }`。首批域：
   - `wen.audio.asset`：Cleaner / Library 的资产域；
   - `wen.audio.bus`：Audio Bus 的设备/会话/路由/快照域。
   Platform 只保存声明，不复制业务对象。
4. **对象引用**：`PlatformObjectRef { domain, type, id, applicationId?, displayName?, metadata? }`。
   资产域仍使用 UUIDv7 Asset ID；Audio Bus 使用自己的设备/会话/路由/快照 ID。
5. **能力**：v1.0 `Capability` 枚举冻结；新域使用可扩展字符串 `CapabilityDeclaration`
   （如 `platform.event.publish`、`audio.device.control`）。授权时枚举与声明按“或”合并。
6. **事件**：新增 `EventType.DomainEvent = 100`、`PublishDomainEvent`。事件信封增加
   `domain`、`eventName`、`subject`、`objects`；不要求 `assetId`。同一幂等键返回原事件。
7. **任务**：新增 `TaskType.DomainTask = 100`；`TaskCreateRequest` / `TaskRecord` 增加
   `domain`、`taskName`、`inputObjects`、`outputObjects`；`TaskResult` 增加
   `objectChanges` / `outputObjects`。资产任务字段保持不变。
8. **不新增 app-to-app 直连 RPC**：跨应用协作继续走 Host 的 Task / Event 链路，
   由 Host 做身份、授权、幂等、因果环和审计。

## 兼容性

- 1.0 JSON 字段不删除、不改义；新字段可被旧客户端忽略。
- 1.0 方法名、能力枚举值、Asset ID / Content ID、事件类型值不变。
- `EventType.DomainEvent` 与 `TaskType.DomainTask` 使用新值 100，不占用旧值。
- DB v2 只新增 `applications.document` 列；旧行仍按 `capabilities` 列回退读取。
- 新方法需要显式能力声明；1.0 应用未声明时继续按原枚举授权。

## 后果

- Audio Bus 可以不创建任何 Sound Asset 就接入平台。
- 新软件优先声明字符串能力，不必每次扩展公共枚举。
- Platform 仍然不知道设备/会话/路由的业务细节；查询与权威写入留在 Audio Bus。
- 真实 Audio Bus 接入仍需单独验收；`MockAudioBus` 只证明协议链路，不代表真实设备控制已验证。
