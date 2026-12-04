# 第三方接入 WEN Audio Platform 指南（历史基线 1.0；现状见文首）

> 适用：AAX 插件、Pro Tools/DAW、剪映、任何第三方工具
> 传输：Windows Named Pipe + JSON-RPC 2.0（不依赖 .NET 语言）
> 参考实现：`tools/ThirdPartyClient`（最小第三方客户端）、`src/WEN.Audio.SDK`（.NET 参考 SDK）

---

## 现状对照（2026-12-04，以代码为准）

本文写于协议 1.0。快速开始的流程仍然有效，但下面这些数字和内容已变：

- **方法总数 47 个 Host 方法 + 1 个通知**（本文按 1.0 的规模写）。
- **新增错误码**：`PLUGIN_PROBE_REJECTED(-32085)`、`PRODUCT_NOT_FOUND(-32086)`。
- **新增只读生态方法**：`GetEcosystemSnapshot` / `ListProducts` / `GetProductManifest`，
  注册即可读（不要求能力声明），只暴露自有产品登记与外部工具的**计数**，不暴露本机路径。
- **文件身份（1.2/ADR-012）**：`BindAssetFile` / `MoveAssetFile` / `SetAssetFileState` /
  `ListAssetFiles` / `GetAssetFileByPath`——重命名不再丢身份，第三方也应尽量按路径先
  `GetAssetFileByPath` 认领已有身份，而不是自己造一个。
- **两套能力并存**：枚举 `Capability` 与字符串 `platform.capability.*`，按「或」合并。

完整基线见 `handoff/README.md`。


## 1. 快速开始（10 分钟接入）

### 1.1 连接

- 管道名：`\\.\pipe\WEN.Audio.Platform.v1`（Windows 命名管道，单实例 Host）。
- Host 未运行：可执行 `WEN.Audio.Platform.Host.exe --data-dir <目录>` 拉起，或引导用户启动。
- 帧协议：**一行一个 JSON 对象 + `\n`**（UTF-8），单帧上限 16MiB。

### 1.2 注册（任何业务调用前必须）

```json
{"jsonrpc":"2.0","id":1,"method":"RegisterApplication","params":{
  "applicationId":"com.example.myplugin",
  "displayName":"My Plugin",
  "version":"1.0.0",
  "kind":"Plugin",
  "capabilities":["Search","Preview"]
}}
```

返回：`{ "token": "<256-bit 令牌>", "protocolVersion": "1.0", "serverTime": "..." }`。
**令牌**：后续业务调用的 `params.token` 携带（见《安全模型》SDK 行为）；注销/超时会话需重新注册。

### 1.3 调用资产查询

```json
{"jsonrpc":"2.0","id":2,"method":"SearchAssets","params":{
  "token":"<令牌>",
  "query":{"text":"door","page":1,"pageSize":20}
}}
```

```json
{"jsonrpc":"2.0","id":2,"result":{"items":[...],"totalCount":3,"page":1,"pageSize":20}}
```

### 1.4 接收事件（可选）

- 发送 `SubscribeEvents {"token":...}`（独立连接上）后，Host 推送：
  ```json
  {"jsonrpc":"2.0","method":"PlatformEvent","params":{ ...EventEnvelope... }}
  ```
- ACK：`AcknowledgeEvent {"token":..., "sequence":42}`；断线重连用
  `SubscribeEvents {"token":..., "fromSequence":<已ACK序号>}` 补拉。

## 2. 能力边界（安全模型摘要）

- 注册时申报 `capabilities`；调用超出能力的方法 → `-32003 CAPABILITY_DENIED`。
- 能力清单见《数据模型规范》ApplicationKind/Capability 枚举：
  Scan/Organize/Move/Rename/Restore/Hash/Search/Preview/Tag/Publish/AssetManagement/
  Resolve/ImportPlace/TimelineRead/TimelineWrite。
- 未注册调用 → `-32001 UNAUTHORIZED`；令牌无效 → `-32002 TOKEN_INVALID`。
- **第三方默认最小能力**：只读查询建议只申 `Search`/`Preview`/`Resolve`。
- `ThirdPartyClient` 工具内置负向验证（调用越权方法必须被拒），接入方可参考其断言。

## 3. 关键规则（消费事件必读，否则数据不一致）

1. **Asset ID 是唯一身份**：本地缓存以 `assetId` 为键，**不得**以路径为键（路径会变）。
2. **Sequence 单调**：按序号处理；`sequence ≤ 已ACK游标` 的事件跳过。
3. **幂等**：同一 `idempotencyKey` 的破坏性动作不执行两次。
4. **PendingVerification 资产**：不得自动合并/删除，必须提示用户确认。
5. **卷离线**：平台不会把资产判 Deleted；离线卷上的资产路径不可用时属于正常状态。
6. **Platform 不动你的文件**：所有移动/重命名由 Cleaner 执行并以事件通知；你只更新缓存。

## 4. 错误处理速查

| code | 处理 |
|------|------|
| -32001/-32002 | 重新 RegisterApplication 拿新令牌 |
| -32003 | 检查申报能力；越权方法停止调用 |
| -32601 | 方法名拼写/版本不兼容；调 `GetPlatformInfo` 核对 |
| -32040 | 协议版本不兼容；按 `CheckCompatibility` 提示升级 |
| -32010 | 资产不存在（可能已删除）；清除本地缓存项 |
| -32603/-32042 | 退避重试；连续失败提示用户 |
| -32050 | 限流；降低轮询频率 |

## 5. 常见接入模式

### 5.1 DAW 素材浏览器（只读）

1. 启动时 `RegisterApplication(kind=Daw, capabilities=[Search,Preview])`。
2. 用户输入 → `SearchAssets`（防抖 300ms）。
3. 双击条目 → `GetAsset` → `locations[primary].path` → DAW 直接播放文件。
4. 长连接收 `AssetMoved` 更新路径缓存（否则用户移动文件后浏览器失效）。

### 5.2 剪辑工具导入（剪映）

1. `ImportPlace` 能力 → `ResolveAsset(assetId)` 拿当前路径。
2. 导入记录 `assetId` + `correlationId`。
3. 时间线读取（未来）：`TimelineRead`（1.0 未开放事件，先只读资产）。

### 5.3 处理类插件发布产物（宪法 1.4）

```json
{"jsonrpc":"2.0","id":9,"method":"PublishAsset","params":{
  "token":"...",
  "path":"D:\\out\\door_processed_v3.wav",
  "sourceAssetId":"<输入资产>",
  "contentHash":"<64 hex 可选>",
  "displayName":"door processed v3",
  "tool":"MyEQ v1.0",
  "taskId":"<如由任务驱动>"
}}
```

返回新 Asset（带 `sourceAssetId` 溯源）。

## 6. 测试你的接入

```bash
# 1. 启动 Host
WEN.Audio.Platform.Host.exe --data-dir E:\Temp\wen-platform-test

# 2. 生成合成夹具（绝不动真实库）
WEN.Audio.Fixtures 已内置合成 WAV 生成（tools/TestRunner 自动执行）

# 3. 跑第三方参考客户端（含负向能力边界验证）
ThirdPartyClient.exe --search=door
```

一致性断言参考 `tools/ThirdPartyClient` 与 `tools/EventSimulator` 的四类场景：
复制幂等 / 离线补拉 / 循环防护 / 乱序 ACK。

## 7. 限制清单（如实告知）

1.0 范围外：跨机/云同步、音频流式传输、UCS 强制目录（可选映射）、
第三方任务认领（1.0 任务面向 SoundCleaner；第三方 default 无 Organize 能力建议）。
1.0 已知限制：单 Host 单机单实例（ADR-009）；Windows-only（Named Pipe）。

## 8. 支持

- 协议/模型/事件/任务规范：`docs/Spec/` 四份 + 错误码 + 状态机。
- 参考 SDK 源码：`src/WEN.Audio.SDK/`（帧读写/请求匹配/自动补拉全部可抄）。
- 问题反馈：协议冻结期变更必须走 ADR（见 docs/ADR/ADR-010 版本化规则）。
