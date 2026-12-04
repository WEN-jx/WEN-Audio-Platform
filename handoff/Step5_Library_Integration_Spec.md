# WEN Sound Library 接入 WEN Audio Platform 接入规范（历史基线 1.0；现状见文首）

> 对象：WEN Sound Library（未来首批接入方之一）｜ 版本：1.0.0 ｜ 状态：已冻结
> 1.1 补充：Library 可继续只用 v1.0 资产 API；参与通用领域任务时增加
> `CapabilityDeclaration("platform.task.initiate")` 与 `wen.audio.asset` 域声明。
> 详见 `docs/Spec/universal-interface.md`。
> 定位：Library 是**资产库的业务权威**（用户标签/收藏/描述/音效包），Platform 是**身份、事件、任务的基础设施**。

---

## 现状对照（2026-12-04，以代码为准）

职责边界一节仍成立，但接入侧有四条新结论（都已在 Library 落地，提交 `63e9346`）：

1. **内置 SDK 已升到 1.4**（本文写 1.0/1.1）。1.2 → 1.4 是纯增量：15 个源文件里只有 5 个有实质变化，
   其余逐字相同，因此升级不需要改动既有调用代码。
2. **声明 `platform.capability.read`**，否则读不到能力说明书（`GetToolCatalog` / `ListTools`）。
3. **断线重连必须重新订阅**。网关重连会重建 `PlatformClient`，而订阅只挂在旧 client 上——
   表现为"显示已连接、但再也收不到事件"，只能重启应用。要监听 `StateChanged` 回到 `Connected` 时重订阅。
4. **未知事件类型不要"不 ACK"**。在存在序号缺口缓冲的前提下，不推进游标会让后续事件全部进缓冲，
   整条同步停摆。正确做法：推进游标 + 计数 + 日志 + 状态区提示，并把"已知但刻意不消费"的类型
   写成显式分支，让 default 只代表"真的不认识"。
5. **哈希回填走 `AssetVersionCreated`**：`Version.ContentSnapshot` 为 `Computed` 时用 `Hash` 回填；
   `AssetHashUpdated` 永远等不到。

完整基线见 `handoff/README.md`。


## 1. 职责边界（宪法 2/5：先划界再动工）

| 职责 | Library | Platform |
|------|---------|----------|
| 用户标签/收藏/描述 | **权威写入方** | 只存 `UserMetadata` 副本（投影） |
| 音效包/库结构/分类 | **权威** | 只存 `LibraryRef` 引用 |
| 物理文件整理（移动/重命名/删除） | 不做 | **也不做**（由 Cleaner 执行，宪法 1.5） |
| 资产身份与位置 | 只读权威 | **权威**（UUIDv7 Asset ID） |
| 内容身份（哈希） | 可提供 | 权威（`sha256:<hex>`） |
| 事件广播/任务交接 | 消费者+发起方 | 基础设施 |

## 2. 接入前置（4 步）

1. 引用 `WEN.Audio.SDK`（`ProjectReference` 或 NuGet 内网包）。
2. 构造 `SdkOptions`：
   ```csharp
   var options = new SdkOptions {
       ApplicationId = "wen.sound-library",
       DisplayName = "WEN Sound Library",
       Version = "1.0.0",
       Kind = ApplicationKind.SoundLibrary,
       Capabilities = [Capability.Search, Capability.Preview, Capability.Tag,
                       Capability.Publish, Capability.AssetManagement, Capability.ImportPlace],
       AutoStartHost = true,   // 连接失败时尝试拉起 Host（可选）
       HostExecutablePath = @"...\WEN.Audio.Platform.Host.exe",
   };
   ```
3. `PlatformClient.ConnectAsync()` → 自动 `RegisterApplication` → 保存返回的令牌。
4. `SubscribeEventsAsync(handler)` → 订阅事件流（断线自动补拉）。

## 3. 资产生命周期接入

### 3.1 发现资产（导入/扫描）

- **有路径**：先 `ResolveAsset`/`SearchAssets(text: 路径片段)` 反查是否已注册；
  未注册 → `CreateAsset(AssetDraft{ locations, contentHash?, metadata, user, libraries })`。
- **有内容**：`SearchAssets(contentId: "sha256:...")` 查重（宪法 4.1：同内容不同路径必须识别为可关联）。
- **注册后把返回的 `assetId` 落库**（Library 本地资产表增 `platform_asset_id` 列，可空）。

### 3.2 用户编辑（标签/收藏/描述）

```
用户编辑 → 本地写库（权威） → UpdateMetadata(assetId, user: UserMetadata{...},
                                              idempotencyKey: "lib-user-{assetId}-{ts}")
   → 本地即时生效（不等 Platform 确认；Platform 是投影不是权威）
   → 失败仅入重试队列
```

**规则**：
- 用户确认元数据走 `UserMetadata`（权威在 Library），与扫描元数据 `AssetMetadata` 分离。
- MetadataSource.User 是用户确认的唯一合法来源；AI 建议必须标 `Ai` 且不得冒充（宪法 5.1）。
- 幂等键防重复提交；同键重放安全。

### 3.3 预览/试听

`GetAsset(assetId)` → `locations[].path` → 本地播放。**Platform 不提供音频流**（超出 1.0 范围）。

### 3.4 需要整理时（发起方角色）

```
用户点"整理" → CreateTask {
    type: OrganizeLibrary,
    targetApplicationId: "wen.sound-cleaner",
    inputAssets: [选中资产],
    parameters: { 规则/分类/保护清单 },   // JsonObject，双方约定 schema
    idempotencyKey: "lib-organize-{batch}"
}
→ 订阅 TaskCompleted 事件 → GetTaskResult 拉结果 → 本地按 changes[] 更新路径显示
```

## 4. 事件消费规则（必须遵守，否则丢/重/乱）

| 规则 | 说明 |
|------|------|
| R1 按 Sequence 排序处理 | 缺口等待补拉，不得跨缺口执行破坏性动作 |
| R2 sequence ≤ 已 ACK 游标 → 跳过 | 视为重复补投 |
| R3 同 IdempotencyKey 不重复执行破坏性动作 | 本地标记已处理的 key |
| R4 `AssetMoved` 先核对 AssetId | 本地路径已一致则跳过（防自重放） |
| R5 `AssetHashUpdated` 才更新本地内容指纹 | Computed 之前的内容指纹不得用于去重 UI |
| R6 `PendingVerification` 事件资产 | UI 必须提示"待确认"，禁止自动合并（宪法 4.1） |
| R7 LoopGuard 拦截的因果链 | 不做二次自动响应（由 Platform 拦截，Library 配合不重试同一因果链） |

## 5. UI 状态规范（宪法第十二部分）

Library 的 Platform 连接状态必须按 `ConnectionState` 展示：
`Connected` = 正常；`Reconnecting` = "正在重连，部分功能暂不可用"；
`Unavailable` = "Platform 未运行，资产身份与同步功能暂不可用，本地功能不受影响"。
**禁止静默失败**：任何依赖 Platform 的操作失败必须让用户看到原因。

## 6. 与 Cleaner 的协作（经 Platform，禁止直连）

```
Library（发起）──CreateTask──► Platform ──► Cleaner（执行）
     ◄──────── TaskCompleted/Accepted events/ACKs ──────┘
```

- Library 不得直接调用 Cleaner 的任何接口，也不读写其数据库。
- 双方经 Platform 事件对账；`correlationId` 贯通一次用户操作。

## 7. 验收清单（Step 5 交付前自查）

- `[ ]` §2 四步接入跑通，令牌保存/重连恢复。
- `[ ]` CreateAsset/ResolveAsset/SearchAssets/UpdateMetadata 四类操作 + 错误处理（对照《API 参考》）。
- `[ ]` 事件订阅断线重连补拉验证（用 `tools/EventSimulator.exe` 的 consumer-offline 场景）。
- `[ ]` CreateTask→TaskCompleted 闭环（用 `tools/MockCleaner.exe` 联调）。
- `[ ]` 幂等键重放不产生重复副作用。
- `[ ]` §§5 UI 状态全部展示。
- `[ ]` Platform 未启动时 Library 本地功能全量可用（降级验证）。

## 8. 已知限制（1.0 范围外，如实列出）

- Platform 不流式传输音频（本地路径播放）。
- 不做跨机同步（Host 单机单实例，ADR-009）。
- 用户元数据权威在 Library，Platform 副本仅用于检索投影。
