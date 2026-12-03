# WEN Platform 现状审计与开发交接报告

- 审计日期：2026-12-03
- 审计对象：WEN Audio Platform（含与 Library / Sound Cleaner / Audio Bus 的互通）
- 审计方式：磁盘定位 → Git 核对 → 读文档 → **读代码** → 实际编译 → 实际跑测试 → 跨仓库只读比对
- 报告用途：交给下一位开发者（Gemini），作为现状的唯一依据之一

> **本报告的口径**：所有结论后面都跟证据（文件:行号 / 测试名 / 提交号 / 实测输出）。
> 凡是没有亲手验证过的，一律写"未验证"，不写"应该"。

---

## 0. 一页速览（先读这一页）

**这是什么**：WEN 音频生态的基础设施层。两个职责：① 资产身份 / 事件 / 任务 的中枢；
② 本机所有软件、插件、音源库、CLI、模型、SDK 的「能力说明书」。

**现在在哪**：Platform 自身 1.4，功能完整、测试 208 例全绿、仓库干净。
但**三个消费方没有一个真正在用它 1.3/1.4 的新能力**——这是当前最大的落差。

**三条红线（违反就会造成不可逆损失）**：

1. **不许新建第二套 Platform**。已有 27 次提交、14,122 行源码、208 例测试。
2. **不许在 Host 进程内加载 VST 插件**。Audio Bus 实测 67 个 VST3 里有 12 个会把宿主进程带崩。
   插件加载只能由有隔离子进程的 Audio Bus 做，Platform 只记账。
3. **不许动 `E:\项目\WEN Sound Cleaner\data\Database\wensoundcleaner.db`**（537,953 行真实数据，
   355 MB）和任何 `*.db` 用户数据库。审计期间我只用 `mode=ro` 只读打开过。

**本轮审计未修改任何代码**：只做了定位、阅读、编译、测试与只读查询。三个消费方仓库一行未动。

**下一步最该做的三件事**（按价值排序，详见 §10）：

1. Audio Bus 接入 `ReportPluginProbe` —— 做完后 69 个插件才可能从"未知"变"可用"。
2. `SetAssetFileState` 接到协议上 —— 文档承诺了、代码有实现、但**调不到**（§8-S1-2）。
3. Library 升级内置 SDK 1.2 → 1.4 —— 否则它连"读能力说明书"的 API 都不存在（§8-S2-4）。

---

## 1. 仓库与版本事实

### 1.1 主仓库

| 项 | 值 |
|---|---|
| 路径 | `E:\项目\platform` |
| 远端 | `ssh://git@ssh.github.com:443/WEN-jx/WEN-Audio-Platform.git` |
| 分支 | `master`（唯一分支，无 tag） |
| HEAD | `cb4ec0b` |
| 提交数 | 27 |
| 工作区 | **干净**（`git status` 无输出） |
| 最新提交 | `cb4ec0b docs: 1.4 验收报告补收尾清理记录`（2026-12-03） |

推送需要专用密钥（默认 `id_ed25519` 会被 GitHub 拒绝）：

```bash
GIT_SSH_COMMAND='ssh -i ~/.ssh/wen_platform_ed25519 -o IdentitiesOnly=yes' git push origin master
```

### 1.2 ⚠️ S0：磁盘上还有一份陈旧副本，**而且 Cleaner 正在编译它**

| 路径 | HEAD | 协议版本 | 落后 |
|---|---|---|---|
| `E:\WEN\WENAudioBus\platform` | `f61d49d`（2026-10-29） | **1.2** | 8 个提交，无 1.3/1.4 任何代码 |

它不只是"多出来的一份"——Cleaner 的本机构建**显式指向它**：

```
E:\项目\WEN Sound Cleaner\src\platform-dependency.local.props:15
  <WenAudioPlatformRoot>E:\WEN\WENAudioBus\platform</WenAudioPlatformRoot>
```

该文件被 `.gitignore:518` 忽略，所以**只有这台机器**走这个路径；仓库约定默认是 `..\WEN-Audio-Platform`。

**后果**：Cleaner 在这台机器上编译的是 Platform **1.2** 的契约。Platform 升到 1.4 之后，
Cleaner 的下一次编译仍在读 1.2 副本——两边都"编译通过"，实际基线不同。
这是最难发现的一类漂移：它不在任何 diff 里。

**正确做法**：把 `WenAudioPlatformRoot` 指向 `E:\项目\platform`，重新编译 Cleaner 并跑它的测试。
**不要**先删旧副本——先确认新指向能编过，再处理旧目录。
### 1.3 三个消费方仓库（本轮只读，未做任何修改）

| 项目 | 路径 | 分支/HEAD | 工作区 |
|---|---|---|---|
| Sound Library | ✅ 代码已接（`PlatformGateway`，离线优先，失败降级不阻塞本机使用） | **1.2**（vendored 源码副本） | 部分 | ❌ 无（1.2 契约里没有这些符号） | 能发事件；说明书读不到；断线后失聪（S1-1） |
| Sound Cleaner | ✅ 生产链路已接（`AppServices.cs:87-92`） | **1.2**（本机指向陈旧副本，§1.2） | 见 Cleaner 平台层 | ❌ | 能跑，但**从未对真实 Host 联调**（S2-7），且默认关闭 |
| Audio Bus | ✅ 已连（握手/注册/列表） | **1.0** | **空集，刻意**（`PlatformContract.cs:249`） | ❌ | 只能握手；注册成了 `Tool` 而非 `AudioBus`（S2-6）；不能上报探测 |

另：`E:\项目\WEN Sound Library\Project-alt-20261013`（`7d46895`，无远程，36 项未提交）是 10 月的旧分支副本。

---

## 2. 编译与测试实测结果

### 2.1 编译

```
命令：dotnet build WEN-Audio-Platform.slnx -t:Rebuild
结果：已成功生成。0 个错误，1 个警告，20.55 秒
```

唯一警告（**既有问题，非本轮引入**）：

```
tests/Integration/SessionLifecycleTests.cs(108,51): warning xUnit1031:
  Test methods should not use blocking task operations
```

### 2.2 测试（全部实跑，非引用历史报告）

| 测试项目 | 通过 | 失败 | 跳过 | 性质 |
|---|---:|---:|---:|---|
| Unit | 120 | 0 | 0 | 真实 SQLite 临时库，无进程 |
| Integration | 45 | 0 | 0 | **真起 Host 进程内 + 真命名管道 + 真 SQLite + 真 SDK** |
| Contract | 14 | 0 | 0 | 纯序列化 / 常量 |
| Migration | 10 | 0 | 0 | 真实 SQLite 文件，含迁移前备份与回滚 |
| Security | 6 | 0 | 0 | 真管道 DACL + 能力授权 |
| Compatibility | 5 | 0 | 0 | 协议版本矩阵 |
| Recovery | 3 | 0 | 0 | 崩溃后事件续传 |
| Performance | 3 | 0 | 0 | 中量级基准 |
| Concurrency | 2 | 0 | 0 | 单写入者 |
| **合计** | **208** | **0** | **0** | — |

### 2.3 未执行 / 无法执行（如实列出）

| 项 | 原因 |
|---|---|
| 真实 Audio Bus 上报插件探测 | **Audio Bus 侧没有实现**，没有生产方，无法执行 |
| VST3/VST2 实际加载验证 | 设计上不由 Platform 做（见红线 2） |
| Library / Cleaner 与本机 Platform 的联调 | 两个仓库有未提交改动/默认关闭，审计期不动它们 |
| 真机 GUI 自动化验证 | 未实现（扫描期间不启动 GUI 程序） |

**Mock 与真实的分界**：`tools/MockLibrary`、`MockCleaner`、`MockAudioBus`、`ThirdPartyClient`
是**模拟客户端**。它们的通过**不等于**真实应用接入成功。真实接入状态见 §9。

---

## 3. 当前架构与模块关系

### 3.1 依赖方向（单向，无环）

```
                    WEN.Audio.Contracts  (2,770 行 / 15 文件)
                    身份 / 模型 / 事件 / 任务 / 能力说明书 DTO
                              ▲
      ┌───────────┬───────────┼───────────┬──────────────┐
      │           │           │           │              │
   Storage     Security     Events      Tasks        Discovery
  2,695 行      284 行      304 行      370 行       4,906 行
  SQLite WAL   令牌/授权   派发/重投  状态机/鉴权   8 个扫描器
      │           │           │           │              │
      └───────────┴─────┬─────┴───────────┘              │
                        ▼                                │
                  WEN.Audio.Protocol  (1,751 行 / 8 文件) │
                  JSON-RPC 分发 + 43 个方法 + 管道服务    │
                        ▲                                │
          ┌─────────────┴─────────────┐                  │
          │                           │                  │
   WEN.Audio.Platform (Host)     WEN.Audio.SDK (811 行)   │
   231 行，单实例 Mutex           C# 客户端               │
                                        └────────────────┘
```

### 3.2 运行形态

- 单 Host 进程（`WEN.Audio.Platform.Host.exe`），单实例（Local Mutex），空闲 5 分钟自退（ADR-009）。
- 传输：Windows 命名管道 `WEN.Audio.Platform.v1` + JSON-RPC 2.0，**帧格式固定**（`Protocol/Framing.cs`）。
- 存储：SQLite WAL，**单写入者**（`Storage/PlatformDatabase.cs` 的 `_writeGate`），21 张表（Schema 5）。
- 事件：`events` 表是事实源（事件溯源），至少一次投递 + 有限重试 + 消费者幂等 + LoopGuard 防环。
- 安全：令牌（进程生命周期）+ 方法→能力授权（`Security/Security.cs`）+ 管道 DACL（仅当前用户）。

### 3.3 代码规模

| 层 | 行数 | 文件 |
|---|---:|---:|
| src 合计 | 14,122 | 72 |
| tests 合计 | 5,605 | — |
| tools（Mock 客户端 + 检查器） | — | 7 个工具 |

---

## 4. 功能完成度矩阵

状态定义：✅ 已实现且有测试证据 ｜ 🟡 部分实现 ｜ 🔵 仅接口/契约 ｜ ❌ 未实现

| 模块 | 状态 | 证据 | 说明 |
|---|:--:|---|---|
| Universal Model（身份/域/对象引用） | ✅ | `Contracts/Ids.cs`、`UniversalModel.cs`；Contract 14 例 | UUIDv7 AssetId/FileId/LocationId，域为身份边界 |
| Protocol（43 方法） | ✅ | `Protocol/ProtocolHandler.cs` 分发 switch；`MethodRegistryTests` 4 例 | 声明==分发，有测试钉住漂移 |
| SDK（C#） | ✅ | `SDK/PlatformClient.cs` 44 个公开方法 | Integration 45 例全部经 SDK 走真管道 |
| Storage（21 表 / 迁移 / 备份） | ✅ | `Storage/SchemaStatements.cs`、`Migrations.cs`、`MigrationBackup.cs` | 迁移前强制备份 + integrity_check |
| Task（状态机 / 参与方鉴权） | ✅ | `Tasks/TaskManager.cs`；Unit 7 例 + Integration | 非法转移抛错，非参与方读不到 |
| Security（令牌 / 能力 / DACL） | ✅ | `Security/Security.cs`；Security 6 例 | DACL 失败时降级为进程默认 ACL（已注释说明） |
| Host IPC | ✅ | `Protocol/PipeServer.cs` + `Framing.cs`；Integration 30+ 例 | 真管道、真进程内 Host |
| 工具发现（软件/插件/预设/模型/CLI/SDK） | ✅ | `Discovery/Scanners/` 8 个扫描器 | 本机实测 279 条 |
| 插件发现 | ✅ | `Vst3Scanner`（moduleinfo + 导出表）、`Vst2Scanner`（VSTPluginMain 标记） | 本机 65 VST3 + 4 VST2 |
| 能力登记（说明书数据库） | ✅ | `Storage/CapabilityStore.cs`、`CapabilityCatalog.cs` | 21 表里的 tools/locations/capabilities |
| 说明书导出 | ✅ | `CapabilityCatalog.ExportAsync` → `ToolCatalogDocument` | 带 `caveats`（"我们不知道什么"） |
| 增量扫描 | ✅ | `ScanSignature.ForTree` + `scan_state` 表 | 279 条 2.9–4.9 s → 0.44 s |
| 音源库分类 | ✅ | `ContentScanners.cs` → `SampleLibrary` / `SampleDirectory` | 本机 `E:\音源库` 2 条素材目录 |
| **插件加载/参数/音频三级验证** | 🟡 | 契约 `Methods.ReportPluginProbe` + `ApplyPluginProbeAsync` | **通道建好，无生产方**（§9.3） |
| **工具调用与外部项目互通** | 🟡 | 见 §9 | Platform 侧完备，消费方未跟上 |
| Mock 环境（4 个模拟客户端） | ✅ | `tools/MockLibrary|MockCleaner|MockAudioBus|ThirdPartyClient` | 仅证明协议可用，**不代表真实应用接入** |

---

## 5. 已完成的功能（含代码位置）

### 5.1 身份与数据

- `AssetId` / `FileId` / `LocationId`（UUIDv7）+ `ContentId`（sha256 规范字符串）——
  `Contracts/Ids.cs`。重命名/移动不换身份，ADR-012。
- 资产-文件映射表 `asset_file_map`，含部分唯一索引 `ux_afm_active_path`（同一路径同时只能有一条 Active）。
- Schema 迁移器：`Migration0001..0005`，每步在事务内执行，**迁移前强制备份并校验**
  （`MigrationBackup.cs`），失败回滚且原库不受损 —— Migration 10 例覆盖。

### 5.2 事件

- 事件信封 + 游标补拉 + 幂等键：`Storage/EventStore.cs`、`Events/Events.cs`。
- 投递有限重试 + 失败记录可查：`event_delivery_failures` 表 + `GetDeliveryFailures`。
- LoopGuard 因果链防循环：`Events/Events.cs`，`DomainEvent` 自触发会被 `-32060` 拒绝。

### 5.3 任务

- 8 方法（Create/Accept/UpdateStatus/Complete/Fail/Cancel/GetResult/ListPending）。
- 状态机校验 + **参与方鉴权**（ADR-014）：非发起方且非执行方读取任务 → `TASK_NOT_AUTHORIZED(-32024)`。

### 5.4 能力说明书（1.3/1.4 主线）

- 8 个扫描器：`Discovery/Scanners/`（PcSoftware / Vst3 / Vst2 / ContentScanners 内 3 个 / LocalModel / CliTool）。
- 注册表只读封装：`NativeRegistry.cs`（advapi32 P/Invoke，32/64 视图，六种值类型）。
- PE 检查器：`PeInspector.cs`（架构、版本资源、导出标记、内容签名前缀）。
- 稳定身份：`ToolIdentity.cs`（VST3 CID → MSI ProductCode → 规格化名 → 路径）。
- 五级验证 + 六档风险：`Contracts/ToolModel.cs`。
- 增量与变化记录：`ScanSignature`、`scan_state`、`discovery_changes`。

**本机实测基线**（`CatalogInspector scan --deep`，Schema 5）：

```
279 条：162 软件 / 65 VST3 / 24 CLI / 21 预设集 / 4 VST2 / 2 素材目录 / 1 SDK
等级：215 Identified · 61 Verified · 1 Invocable · 0 Controllable
状态：273 Active · 6 NeedsReview（注册表残留）
```

---

## 6. 部分完成的功能（最容易被误判的一块）

| 项 | 已有的 | 缺的 | 后果 |
|---|---|---|---|
| 插件三级验证 | 方法、落库、抬等级、身份防冒充、3 例单测 + 2 例集成 | **没有生产方**（Audio Bus 未接） | 69 个插件全部停在 `Discovered`，"能不能加载"仍是未知 |
| `Controllable` 等级 | 提升逻辑（`automationVerified=true` 触发） | 无任何真实样本 | 该等级目前是空的 |
| Cleaner 接入 | 生产链路**已完整接入 1.0 契约**：`PlatformGateway` 装配在 `AppServices.cs:87-92`，`EnsurePlatformAssetAsync` 走真实 SDK（`PlatformGateway.cs:380-398`），`FileAssetMapStore` 已在生产路径（`MainViewModel.cs:1109` 等），任务循环 `PlatformTaskCenter` 已接 | ① `PlatformIntegrationOptions.Enabled` 默认 `false`（`:58`，`:22` 注释「刻意如此」）；② 32 项接入测试**全部用测试替身**，无真实 Host 联调；③ 本机构建读的是 1.2 契约（§1.2） | 能跑，但没在真实 Host 上验证过，且构建基线是陈旧副本 |
| Library 接入 | `PlatformGateway`（离线优先封装官方 SDK），`src/WENSoundLibrary.Core/Platform/` | **内置 SDK 只有 1.2**；无能力目录调用 | 见 §8-S2-4 |
| 音源库版本号 | 6 种描述文件识别 | `.nicnt` 是私有二进制，版本常读不出 | 版本字段为 `null` |
| 增量粒度 | "扫描器@根目录"级 | 未下沉到"单插件 (mtime,size)" | 插件上千后需改造 |

---

## 7. 未完成的功能

1. **Audio Bus → Platform 的插件探测上报**（最高价值，§9.3）。
2. **`SetAssetFileState` 未接入协议**：实现存在、文档三处指引调用、但没有方法常量/分发/授权（§8-S1-2）。
3. **5 类事件永不产生**：`AssetDeleted`、`AssetRestored`、`AssetHashUpdated`、`FolderChanged`、`LibraryChanged`
   （`src/` 内 `EventType.X` 出现次数均为 0，见 §8-S3-1）。
4. 音源库"库根目录"的持久化配置界面（仅 API 与命令行）。
5. GUI 自动化的实测验证（当前只给弱信号）。
6. 多语言 SDK（只有 C#）。

---

## 8. 已发现的问题（按严重程度）

### S0 — 构建基线漂移（最隐蔽，优先处理）

#### S0-1 Cleaner 编译的是 1.2 的陈旧副本

- 证据：`E:\项目\WEN Sound Cleaner\src\platform-dependency.local.props:15`
  → `<WenAudioPlatformRoot>E:\WEN\WENAudioBus\platform</WenAudioPlatformRoot>`；
  该副本 `src/WEN.Audio.Contracts/UniversalModel.cs` 的 `Current = "1.2"`；
  文件被 `.gitignore:518` 忽略，不进版本控制。
- 后果：Platform 已到 1.4，Cleaner 仍按 1.2 编译。双方都能编译通过，但契约不同版；
  一旦 Platform 改了某个 1.1/1.2 时期的语义，Cleaner 只会在运行时出错，而且查不到 diff。
- 这不是"多一个目录"的卫生问题，是**构建正确性问题**。
- 建议：把该属性改为 `E:\项目\platform`，重编 Cleaner + 跑它自己的测试（Cleaner 有 680+ 单测）。
  若编译报错，说明 1.2→1.4 存在破坏性变更，需要在 Cleaner 侧适配（这正是这条要先做的原因）。

#### S0-2 Cleaner 的施工单信息已过期

- 证据：`handoff/DeepSeek_Cleaner_Integration_SOP.md:3` 写"对象项目：`E:\WorkBuddy Ai\SoundCleaner\`"，
  该路径在本机不存在；真实代码在 `E:\项目\WEN Sound Cleaner\src`。
  SOP 标题仍写"接入 WEN Audio Platform **1.0**"，而设计里只有 1 列 `asset_id`。
- 另：Cleaner 实际 `FileAssetMap` 表有 **两列** `asset_id` + `platform_asset_id`
  （只读查询 `PRAGMA table_info(FileAssetMap)` 可复现），与施工单设计不一致。
- 后果：任何按施工单施工的人都会走错路径、建错列。


### S1 — 会造成数据或功能实质损失

#### S1-1 Library 断线重连后**永久失聪**

- 证据：`E:\项目\WEN Sound Library\Project\src\...\Platform\PlatformGateway.cs` 的重连路径只重建连接，
  不重新 `SubscribeEvents`。
- 后果：任何一次传输错误之后，Library 再也收不到 `AssetCreated` 等事件，且**不会有任何报错**。
- 影响面：Library 的实时同步功能形同失效，直到重启应用。
- 建议：重连成功后必须重新订阅并从头补拉（Platform 侧 `SubscribeEvents` 支持从游标补拉，接口已就绪）。

#### S1-2 文档承诺的 `SetAssetFileState` **调不到** —— ✅ 已修复（2026-12-03，见 §14）

- 证据：
  - 实现：`src/WEN.Audio.Protocol/PlatformServices.cs:578` `SetAssetFileStateAsync`
  - 缺失：`Contracts/JsonRpcModel.cs` 中**没有**对应 `Methods` 常量；
    `Protocol/ProtocolHandler.cs` 中**没有**分发分支；`Security/Security.cs` 授权表中**没有**条目。
  - 但文档三处指引调用：`docs/Spec/event-protocol.md:57`、`:58`、`docs/Spec/implementation-status.md:81`
    （"文件消失请用 `SetAssetFileState(Missing)`"）。
- 自动化核查：对 `PlatformServices` 的 32 个公开方法做"是否被 ProtocolHandler 引用"扫描，
  **唯一孤儿就是它**。
- 后果：任何按文档实现"文件消失"的消费方，调用时拿到 `METHOD_NOT_FOUND(-32601)`；
  而这条路径正是 Platform 用来替代"删除事件"的官方方案，断了就只剩"什么都不做"。
- 严重度说明：不损坏数据，但**文档与实现矛盾**，会让消费方写出永远失败的代码。
- 建议：补 `Methods.SetAssetFileState` + 分发 + 授权（`Capability.Organize|Scan|AssetManagement`）+ 1 例集成测试。

#### S1-3 Cleaner 真实数据库与程序默认数据目录**不是同一个**

- 证据（只读查询）：

| 库文件 | user_version | 表 | Files 行数 | 修改时间 | 大小 |
|---|---:|---|---:|---|---:|
| `E:\WEN Sound Cleaner Data\Database\wensoundcleaner.db`（**程序默认**，`AppPaths.cs:15`） | 3 | 含 `FileAssetMap` | **0** | 2026-10-31 | 68 KB |
| `E:\项目\WEN Sound Cleaner\data\Database\wensoundcleaner.db`（项目内） | 2 | 无 `FileAssetMap` | **537,953** | 2026-10-12 | 355 MB |

- 后果：按默认配置启动 Cleaner，打开的是**空库**（0 行），原有 53 万条素材不可见。
  同时，真实库仍停在 v2，没有 Platform 接入所需的 `FileAssetMap` 表。
- **必须由用户确认**：哪一个是"当前在用的库"。可能是项目内那份为历史快照，也可能是数据被误置。
  审计期**未做任何写入或迁移**。
- 建议：先确认，再决定"迁移真实库"还是"改默认数据根"。不要自动迁移。

#### S1-4 Cleaner 删库会把 Platform 资产身份一起删掉

- 证据（只读 `PRAGMA foreign_key_list(FileAssetMap)`）：
  `FOREIGN KEY (file_id) REFERENCES Files (Id) ON DELETE CASCADE`。
- 后果：用户在 Cleaner 里删掉一个「库」，`Files` 行被级联删除 → `FileAssetMap` 映射一并消失 →
  该文件在 Platform 侧的资产身份再无关联。这与 Platform 宪法第 3 条「资产身份不可丢失」直接冲突。
- 注意：`platform_asset_id` 可空是**有意设计**（DDL 注释写明"未在 Platform 创建资产时为 NULL 是正常状态"），
  不要把它当缺陷。真正的问题是 CASCADE。
- 建议：改成 `ON DELETE RESTRICT` 或软删除（`deleted_at`），让映射独立于文件行存活。

#### S1-5 Cleaner 从未调用 `BindAssetFile` / `MoveAssetFile`

- 证据：Cleaner 的 Platform 层只调 `CreateAsset` 与 `UpdateAssetLocation`；
  全仓库 grep `BindAssetFile|MoveAssetFile|ListAssetFiles` → 无调用。
- 后果：Platform 1.2 引入的公共文件身份（FileId/LocationId，ADR-012）在 Cleaner 这条链上**没有落地**。
  Cleaner 用自己的 `(LibraryId, FullPath)` + 自建映射表，Platform 侧的 `asset_file_map` 表是空的。
- 影响：Platform 无法回答"这个文件现在叫什么叫什么名字/在哪"，跨应用的文件级追溯仍靠 Cleaner 自己。
- 建议：接入 `BindAssetFile`（建/取身份）与 `MoveAssetFile`（改名/移动），替换 `UpdateAssetLocation` 的单点写入。


### S2 — 会阻塞后续开发

#### S2-1 Audio Bus 未上报插件探测 → 说明书里的插件全是"未知" —— ✅ 已修复（2026-12-03，见 §15）

- 证据：
  - Audio Bus 的 `Integration/PlatformContract.cs:45` `ClientProtocolVersion = "1.0"`；
    `:249` 注释写明"能力集**刻意留空**"。
  - 全仓库 grep `ListTools|GetToolCatalog|ReportPluginProbe|DiscoverTools` → **0 命中**。
  - Platform 侧 `ReportPluginProbe` 要求 `platform.capability.verify` 声明，Audio Bus 连 `capability.read` 都没有。
- 后果：1.3/1.4 的核心产品目标（"Sound Designer 不用自己研究电脑里装了什么"）在插件这一半没落地。

#### S2-2 Library 等一个**永不发生**的事件

- 证据：Library 订阅并处理 `AssetHashUpdated`；Platform 侧 `EventType.AssetHashUpdated` 出现次数 **0**
  （`grep -rn "EventType.AssetHashUpdated" src/` 无结果，`Contracts/Enums.cs` 定义除外）。
- **2026-12-03 补充核实（比原结论更严重）**：Platform 不仅没有发出该事件，**连"给已有资产写回哈希"的
  入口都没有**。服务层只有两处写 `Content`：`CreateAsset`（`PlatformServices.cs:204`）与
  `CreateAssetVersion`（`:440`）。`UpdateMetadataAsync` 只接受 `AssetMetadata`/`UserMetadata`，
  改不了 `Content.Hash`；协议上也没有 `SetAssetHash` 之类的方法。
  所以 `AssetHashUpdated` 无从产生——不是"忘了发"，是**无处可发**。
- 后果：Library 的哈希回填流程永远等不到，界面上表现为"哈希一直待计算"。
- 两条可行路线（详见 §10 第 3c 步）：
  - **路线 A（零 Platform 改动）**：让计算结果走 `CreateAssetVersion`，哈希落在信封的
    `EventEnvelope.ContentId`（`EventsModel.cs:37`）；Library 改消费 `AssetVersionCreated`。
    代价：凭空产生版本号，语义不干净。
  - **路线 B（需 Platform 改）**：新增 `SetAssetHash` 方法 + 发 `AssetHashUpdated`。
    与闭环 1 的 `SetAssetFileState` 是同一类缺口，建议**一起补**。

#### S2-3 Library 静默丢弃 7 类事件并推进游标

- 证据：Library 的事件处理器只 switch 部分类型，其余落到默认分支后仍 `Acknowledge`。
- 后果：事件被标记为"已消费"但无人处理，事后无法补拉（游标已前移）。

#### S2-4 Library 内置的是 Platform **1.2** 的契约，落后两个版本

- 证据：`E:\项目\WEN Sound Library\Project\src\vendor\` 下有 `WEN.Audio.Contracts`、`WEN.Audio.SDK` 的**源码副本**；
  `vendor/WEN.Audio.Contracts/UniversalModel.cs:14` → `Current = "1.2"`；
  契约目录里**没有 `ToolModel.cs`**（1.3 引入）。
- 后果：Library 在编译期就**不存在** `Methods.ListTools` / `GetToolCatalog` 这些符号，
  所以"Library 读取能力说明书"这件事**在真实 Library 里从未发生**。
- ⚠️ **自我更正**：Platform 1.3/1.4 验收报告里写的"Library 能读取能力说明"，
  指的是**我在集成测试里模拟的 Library 客户端**，不是真实 Library。这是典型的
  "Mock 通过被当成真实通过"，本报告据此更正。

#### S2-5 Cleaner 的接入开关默认关闭，且施工单指向的路径不存在

- 证据：
  - `PlatformIntegrationOptions.cs:58` `Enabled` 默认 `false`（`:22` 注释：刻意如此，保证单机可用）。
  - `handoff/DeepSeek_Cleaner_Integration_SOP.md:3` 写"对象项目：`E:\WorkBuddy Ai\SoundCleaner\`"，
    该路径在本机**不存在**；真实代码在 `E:\项目\WEN Sound Cleaner\src`。
  - 该 SOP 的编号体系还是 1.0 时代（"接入 WEN Audio Platform 1.0"）。

#### S2-6 Audio Bus 注册成了 `Tool`，不是 `AudioBus` —— ✅ 已修复（见 §15）

- 证据：`WENAudioBus-V3/src/WenAudioBus/Integration/PlatformContract.cs:269` `public const string Kind = "Tool";`
  （`:265` 注释写明对应 `ApplicationKind.Tool = 6`）。
  Platform 的枚举里 `AudioBus = 7` 是专为它加的（`Contracts/Enums.cs`）。
- 后果：`ListApplications()` 按 `Kind == AudioBus` 筛选时找不到 Audio Bus；
  任何按类型分派的逻辑（含未来"谁是音频宿主"的判断）都会漏掉它。
- 建议：改注册 Kind 为 `AudioBus`，并把它加入 `CheckCompatibility` 的回归测试。

#### S2-7 Cleaner 的 32 项接入测试全部使用测试替身，重连逻辑从未对真实 Host 验证

- 证据：Cleaner 接入测试用 fake/mock 的 SDK 与网关；`R3`（重连）场景没有真实管道。
- 后果：S1-1（Library 重连失聪）是同类问题，Cleaner 是否存在同样的重连缺陷**目前未知**。
- 建议：至少做一次"真 Host + 真 Cleaner 接入层"的联调用例，覆盖断开→重连→补拉。


### S3 — 一致性与维护性问题

#### S3-1 五类事件声明了但没有任何产生路径

`AssetDeleted`、`AssetRestored`、`AssetHashUpdated`、`FolderChanged`、`LibraryChanged`。
代码扫描结果：`src/` 内 `EventType.<X>` 除枚举定义外出现 **0** 次。
`docs/Spec/event-protocol.md` 已如实标注（这是好的做法），但消费方不一定读那张表。

#### S3-2 陈旧副本 `E:\WEN\WENAudioBus\platform`（落后 8 个提交）

见 §1.2。风险是"有人以为是主仓库"。

#### S3-3 缺少"文档提到的 API 必须存在"的契约测试 —— ✅ 已修复（见 §14）

`MethodRegistryTests` 保证了"常量 == SupportedMethods == 分发"，但**不保证文档里写的 API 存在**。
S1-2 就是从这个缝里漏过去的。建议加一个测试：解析 `docs/Spec/api-reference.md` 表格里的方法名，
断言每个都在 `Methods` 里。

#### S3-4 一个既有编译警告 —— ✅ 已消除（见 §14）

`tests/Integration/SessionLifecycleTests.cs:108` `xUnit1031`（阻塞式等待）。不影响正确性，建议改 `await`。

#### S3-5 Library 有 16 项未提交改动（AI 分类功能在开发中）

`git status` 显示修改了 `MainViewModel`、`AiClassifyService`、`AiModelCatalog` 等，
新增未跟踪目录 `src/.../Ai/Models/ced-base/`（模型文件）。**审计期一行未动**。
任何对 Library 的修改都必须先与这些改动合并，不能直接覆盖。

#### S3-6 `handoff/` 目录整体停留在 1.0 时代

`AudioBus_Integration_Spec.md`、`Step5_Library_Integration_Spec.md`、`ThirdParty_Integration_Guide.md`
的协议基线和方法清单需要与 1.4 的 `docs/Spec/api-reference.md` 对账，否则第三方照旧文档接入必然踩空。

---

#### S3-7 Cleaner 测试把 `E:\` 硬编码进了断言

- 证据：`src/tests/WENSoundCleaner.Tests/AppPathsTests.cs:27`
  `Assert.Equal(@"E:\WEN Sound Cleaner Data\Database\wensoundcleaner.db", paths.DatabaseFile);`
- 后果：换机器/换盘符，或将来把数据根做成可配置，这条测试必然失败——而它测的其实是路径拼接规则。
- 建议：断言 `Path.Combine(DataRoot, "Database", "wensoundcleaner.db")`，不写死盘符。

#### S3-8 审计时的命名陷阱：Audio Bus 里有个 `Platform/` 目录，但不是 Platform 集成

- `WENAudioBus-V3/src/WenAudioBus/Platform/` 是**桌面外壳**相关代码，与 WEN Audio Platform 无关。
  真正的集成在 `Integration/`。
- 后果：任何 grep `Platform` 的审计都会在这里误报。写工具或做检查时要限定 `Integration/`。


## 9. 与三个消费方的互通状态

### 9.1 总表

| 消费方 | 是否连 Platform | 用的版本 | 声明能力 | 调用 1.3/1.4 新方法 | 结论 |
|---|---|---|---|---|---|
| Sound Library | ✅ 代码已接（`PlatformGateway`，离线优先，失败降级不阻塞本机使用） | **1.2**（vendored 源码副本） | 部分 | ❌ 无（1.2 契约里没有这些符号） | 能发事件；说明书读不到；断线后失聪（S1-1） |
| Sound Cleaner | ✅ 生产链路已接（`AppServices.cs:87-92`） | **1.2**（本机指向陈旧副本，§1.2） | 见 Cleaner 平台层 | ❌ | 能跑，但**从未对真实 Host 联调**（S2-7），且默认关闭 |
| Audio Bus | ✅ 已连（握手/注册/列表） | **1.0** | **空集，刻意**（`PlatformContract.cs:249`） | ❌ | 只能握手；注册成了 `Tool` 而非 `AudioBus`（S2-6）；不能上报探测 |

### 9.2 协议一致性检查

| 检查项 | 结果 |
|---|---|
| 管道名一致 | ✅ 三方都用 `WEN.Audio.Platform.v1` |
| JSON-RPC 帧一致 | ✅ 都遵循 `Framing.cs` 的长度前缀帧 |
| AssetId 语义一致 | ✅ Library 用 Platform 的 UUIDv7；Cleaner 用自己的 `(LibraryId, FullPath)` + 映射表 |
| 事件类型一致 | ⚠️ 名字一致，但 5 类永不发出（S3-1），Library 还在等其中一个（S2-2） |
| 能力声明一致 | ❌ 只有 Library 声明了部分；Audio Bus 为空；Cleaner 默认不连 |
| 协议版本 | ❌ 三个消费方分别停在 1.2 / 1.0 / 1.0，Platform 已是 1.4 |
| 硬编码绝对路径 | Platform `src/` **无**；Cleaner 仅测试里有 `E:\SFX` 之类夹具路径；真正的硬编码是数据根 `E:\WEN Sound Cleaner Data`（`AppPaths.cs:15`） |

### 9.3 Audio Bus 的插件探测：最合适的接入点

- Audio Bus 的插件宿主是**隔离子进程**：`src/WenAudioBus/Core/Plugins/Bridge/PluginBridgeProtocol.cs`
  （注释里写明实测 67 个 VST3 有 12 个会崩宿主，所以必须独立地址空间）。
- 它已经有加载结果（成功/失败/崩溃），但没有上报通道。
- 建议接入点：在 Audio Bus 拿到子进程返回的加载结果之后、更新自身状态之前，
  调 `PlatformClient.ReportPluginProbeAsync`（Platform SDK 1.4 已有该方法），
  传 `toolId`（优先）或 `cid` + `load` + `parametersReadable` 等。
- Platform 侧无需改动：`ApplyPluginProbeAsync` 已支持按 `toolId`/`Cid` 匹配并只抬对应能力的等级
  （`CapabilityCatalog.cs` 的 `Elevate`）。

---

## 10. 下一阶段建议开发顺序

按"投入产出比 × 解除阻塞数"排序。**每步都能独立验收，不要并行开工。**

### 第 0 步：把 Cleaner 的构建基线掰回主仓库（30 分钟，必须先做）

- 改哪里：`E:\项目\WEN Sound Cleaner\src\platform-dependency.local.props:15`，
  把 `E:\WEN\WENAudioBus\platform` 改成 `E:\项目\platform`。
- 然后：重编 Cleaner，跑它自己的测试（680+ 单测）。
- 为什么第 0：在基线漂移的情况下做任何跨仓库改动，都无法判断是"你的改动错了"还是"两边版本不同"。
- 如果编译报错：**这就是收获**——它精确告诉你 1.2→1.4 有哪些破坏性变更，需要在 Cleaner 侧适配。
  不要退回旧路径来"让它编过"。


### 第 1 步：Audio Bus 接入插件探测上报（最高价值）

- 改哪里：Audio Bus `Core/Plugins/`（拿到加载结果处）+ `Integration/PlatformAdapter.cs`（新增上报方法）。
- 前置：Audio Bus 需在注册时声明 `platform.capability.verify`，并把 `ClientProtocolVersion` 提到 1.4
  （否则 `CheckCompatibility` 仍按 1.0 判，虽然 1.x 兼容，但能力声明缺失会导致 `CAPABILITY_DENIED`）。
- 为什么第一：一次对账能让几十个插件从"未知"变"已验证"，说明书才对 Sound Designer 有用。

### 第 2 步：`SetAssetFileState` 接到协议（1 小时级）

- 改哪里：`Contracts/JsonRpcModel.cs`（加常量）、`Protocol/ProtocolHandler.cs`（加分发）、
  `Security/Security.cs`（加授权）、`SDK/PlatformClient.cs`（加方法）、`tests/Integration`（加 1 例）。
- 顺手补 S3-3 的"文档 API 必须存在"契约测试，防止同类问题再漏。

### 第 3 步：Library 的 SDK 升级与事件处理修正

- 3a. 把 `src/vendor/` 的契约与 SDK 从 1.2 升到 1.4（**保留它自己的 vendor 模式**，不要改成项目引用，
  否则跨机器构建会断）。
- 3b. 修 S1-1（重连后重新订阅 + 补拉）。
- 3c. 定 S2-2 的方案（Platform 补"补算哈希"入口，或 Library 改用 `AssetVersionCreated`）。
- 3d. 修 S2-3（未处理的事件不要 ACK）。
- 注意：先与那 16 项未提交改动合并，别覆盖。

### 第 4 步：Cleaner 数据路径澄清（**必须先问用户**）

- 不要自动迁移任何库。先确认 §8-S1-3 的两个库哪个是现役。
- 若确认真实库在项目内：要么改 `AppPaths.DefaultDataRoot`，要么在启动参数里指定数据根。
- 接入开关的启用时机，也应由用户决定。

### 第 5 步：增量下沉到单插件粒度（性能，非阻塞）

- 当插件数接近 1000 时再做，当前 65 个无需优化。

---

## 11. 每个待办事项的验收标准

| # | 事项 | 验收标准（可执行） |
|---|---|---|
| 1 | Audio Bus 上报探测 | ① Audio Bus 注册后 `GetApplicationCapabilities` 能查到 `platform.capability.verify`；② 加载一个有插件的工程后，Platform 侧 `GetTool <id>` 的 `host-load.level` 从 `Discovered` 变 `Invocable`；③ 崩溃插件对应记录的 `doesNotSupport` 含"加载失败"且**没有**升到 `Invocable`；④ 在 Platform 仓库跑 `CatalogInspector list --kind vst3plugin` 能看到等级变化 |
| 2 | `SetAssetFileState` 上线 | ① `Methods` 常量存在且 `GetPlatformInfo().SupportedMethods` 含之（`MethodRegistryTests` 会自动覆盖）；② 未授权客户端调用得 `CAPABILITY_DENIED`；③ 授权客户端把某文件置 `Missing` 后，`GetTool`/`ListAssetFiles` 能读到状态变化，且**资产身份不变**；④ 新增集成测试用例在 CI 里跑绿 |
| 3a | Library SDK 升级 | ① `vendor/WEN.Audio.Contracts/UniversalModel.cs` 的 `Current == "1.4"`；② Library 能编译通过 `Methods.ListTools`；③ Library 侧新增一例集成测试，用 `FakePlatformHost` 返回一份 catalog 并解析成功 |
| 3b | Library 重连 | ① 断开管道 → 重连 → 能重新收到事件（用 `FakePlatformHost` 模拟断开）；② 重连后 `lastDeliveredSequence` 连续，无丢事件 |
| 3c | 哈希事件 | 要么 Platform 事件出现次数从 0 变 ≥1 并有测试，要么 Library 改为消费 `AssetVersionCreated`，二选一，**不能两边都等** |
| 3d | 不丢事件 | Library 对未处理类型不 ACK；补一例测试断言"未知类型不推进游标" |
| 4 | Cleaner 路径 | ① 用户确认现役库；② 启动后 `Files` 行数 == 537,953（或确认后的实际值）；③ 真实库完成 `FileAssetMap` 迁移（**先备份**，Platform 的 `MigrationBackupPolicy` 可复用） |
| 5 | 增量下沉 | 插件数 ≥1000 时，二次扫描耗时 < 首次的 20%，且 `updated=0` |
| 0 | Cleaner 构建基线 | ① props 指向 `E:\项目\platform`；② Cleaner 编译通过（或列出必须适配的破坏性变更清单）；③ Cleaner 测试通过数与改动前一致 |
| 1b | Cleaner 文件身份 | ① 触发一次改名后，`GetTool`/`ListAssetFiles` 能查到同一 FileId 的新位置；② Cleaner 库 `FileAssetMap` 与 Platform `asset_file_map` 行数对得上（抽样 100 条） |
| 1c | 删库不丢身份 | 删除一个测试库后，`FileAssetMap` 的映射仍在（或标记删除而非物理删除）；`PRAGMA foreign_key_list` 显示不再是 CASCADE |
| 2b | Audio Bus 类型 | `ListApplications()` 结果里 Audio Bus 的 `kind == "AudioBus"`，不是 `"Tool"` |

---

## 12. 已知风险与不能擅自修改的部分

### 绝对不能做

1. **不要新建第二套 Platform**。已有 27 次提交、208 例测试、21 张表。
2. **不要在 Host 进程内加载 VST 插件**（红线 2）。插件崩宿主是实测事实，不是理论风险。
3. **不要删/改任何 `*.db`**，尤其 `E:\项目\WEN Sound Cleaner\data\Database\wensoundcleaner.db`（537,953 行）。
4. **不要动 Library 的 16 项未提交改动**，也不要 `git checkout` 覆盖它们。
5. **不要删 `E:\WEN\WENAudioBus\platform`**（陈旧副本）——是否删除需用户确认，它可能含未推送内容
   （虽然当前工作区干净、HEAD 已知）。
6. **不要为了"测试通过"而改测试预期或跳过用例**。
7. **不要把 Mock 通过当作真实接入通过**（§2.3）。

### 需要谨慎

- `platform-dependency.local.props` 是本机文件（gitignore），改它不影响别人，但**必须告诉用户改了**——
  否则下次换机器又指回旧副本，问题静默复发。
- 迁移真实库前必须备份；Platform 已验证的备份机制是 `Storage/MigrationBackup.cs`。
- 修改协议时要同步四处：`Contracts/JsonRpcModel.cs`、`ProtocolHandler`、`AuthorizationService`、`SDK`，
  以及 `MethodRegistryTests`（它会自动抓"声明了没实现"，但抓不到"实现了没声明"）。
- 增量扫描的签名深度是**按扫描器特性**定的，改浅会漏"就地升级"（已在 ADR-016 记录）。

### 两个"看起来是 bug 其实不是"

- `AssetDeleted` 永不出现：设计如此（资产是逻辑实体，文件消失 ≠ 资产删除）。
- 插件全部停在 `Discovered`：不是扫描器坏了，是**没有生产方上报**（S2-1）。

---

## 13. 审计方法与局限

**做过**：磁盘定位 5 个候选目录 → Git 状态核对 → 读 README/ADR/Spec/reports → 读源码（Platform 全量结构、
Discovery 关键类、Protocol 分发、Storage 迁移、Security 授权）→ 全量重建 → 208 例测试 → 代码质量扫描
（TODO/占位/静默 catch/硬编码路径/孤儿方法）→ 三个消费方仓库只读比对 → Cleaner 两个库只读查询。

**没做（并说明原因）**：
- 没有逐行读完 Library（58 提交）、Cleaner（19 提交）、Audio Bus（190 提交）的全部源码。对三个消费方各做了一次定向审计：Library 看 Platform 接入/事件处理/SDK 版本；Cleaner 看 Platform 层/数据路径/表结构；Audio Bus 看 Integration/ 与插件桥。**未覆盖**的是与 Platform 无关的业务逻辑（如 Library 的 AI 分类、Cleaner 的整理算法）。
- 没有启动 Library / Cleaner 做真机联调（两者都有未提交改动或默认关闭，不该在审计期扰动）。
- 没有删除或修改任何文件；本轮**没有产生任何代码改动**。

**证据可复现**：本报告引用的每条命令都可直接重跑（见附录 A）。

---

## 附录 A：常用命令

```bash
# 编译
cd /e/项目/platform
"C:\Program Files\dotnet\dotnet.exe" build WEN-Audio-Platform.slnx -t:Rebuild

# 全量测试
"C:\Program Files\dotnet\dotnet.exe" test WEN-Audio-Platform.slnx --no-build --nologo

# 本机能力扫描（不启动 Host）
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe scan --data E:\Temp\wen-audit --deep
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe list --data E:\Temp\wen-audit --kind vst3plugin
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe history --data E:\Temp\wen-audit
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe diag    # 发现结果为 0 时先看这里

# 推送（必须用专用密钥）
GIT_SSH_COMMAND='ssh -i ~/.ssh/wen_platform_ed25519 -o IdentitiesOnly=yes' git push origin master
```

## 附录 B：关键术语

| 术语 | 含义 |
|---|---|
| ToolId | 工具稳定身份：VST3 CID → MSI ProductCode → 规格化名 → 路径 |
| VerificationLevel | Discovered < Identified < Verified < Invocable < Controllable，只升不虚报 |
| RiskLevel | ReadOnly / Normal / Reversible / Irreversible / Network / Costly，取各项最高 |
| SampleLibrary vs SampleDirectory | 前者有库描述文件（宿主能加载），后者只是有音频的文件夹 |
| scope | 增量扫描的作用域，形如 `vst3@c:\program files\common files\vst3` |

## 附录 C：证据索引

| 结论 | 证据位置 |
|---|---|
| 43 个协议方法 | `src/WEN.Audio.Protocol/PlatformServices.cs` `AllMethods()` |
| 21 张表 | `src/WEN.Audio.Storage/SchemaStatements.cs` |
| 208 例测试 | §2.2，逐项目实测输出 |
| 唯一孤儿方法 | 对 32 个 `PlatformServices` 公开方法的引用扫描 → `SetAssetFileStateAsync` |
| 5 类事件无产生路径 | `grep EventType.X src/` 计数为 0 |
| Library 停在 1.2 | `Project/src/vendor/WEN.Audio.Contracts/UniversalModel.cs:14` |
| Cleaner 开关默认关 | `Cleaner/src/src/WENSoundCleaner.Core/Platform/PlatformIntegrationOptions.cs:58` |
| Cleaner 数据根 | `Cleaner/src/src/WENSoundCleaner.Core/AppPaths.cs:15` |
| AudioBus 协议 1.0 | `WENAudioBus-V3/src/WenAudioBus/Integration/PlatformContract.cs:45` |
| AudioBus 能力空集 | 同上 `:249` 注释 |
| 陈旧副本落后 8 提交 | `E:\WEN\WENAudioBus\platform` HEAD `f61d49d` |

---

## 14. 闭环 1 落地记录（2026-12-03，提交 `f8fe937`）

审计发现的问题里，有三条与 Platform 自身直接相关，已在本轮修复并验证。

| 项 | 改动 | 验证 |
|---|---|---|
| S1-2 `SetAssetFileState` 调不到 | `Contracts/JsonRpcModel.cs` 加常量；`Contracts/FileModel.cs` 加 `AssetFileStateRequest`；`ProtocolServices.AllMethods` 登记；`ProtocolHandler` 加分发与处理器；`Security` 加授权；`SDK` 加 `SetAssetFileStateAsync`；`api-reference.md` 补行 | 集成测试 `AssetFileStateTests` 2 例：无权限被拒（`CAPABILITY_DENIED`）且状态未被改动；标记 `Missing` 后 `FileId`/`AssetId` 不变、可读回、可改回 `Active` |
| S3-3 文档漂移无兜底 | `MethodRegistryTests.ApiReference_Documented_Methods_Are_All_Declared`：解析 `api-reference.md` 表格首列，断言每个方法名都有对应常量 | **反向验证过**：把文档里的方法名故意改错，测试立即失败并指名 `SomeMethodThatDoesNotExist` |
| S3-4 `xUnit1031` 警告 | `SessionLifecycleTests.cs:108` 的 `.Result` 改为 `await` | 重建后 **0 警告** |

验证结果：

```
dotnet build WEN-Audio-Platform.slnx -t:Rebuild   → 0 错误 0 警告
dotnet test  WEN-Audio-Platform.slnx              → 211 例通过，0 失败 0 跳过
（Unit 120 / Integration 48 / Contract 14 / Migration 10 / Security 6 / Compatibility 5 / Recovery 3 / Performance 3 / Concurrency 2）
```

另更正一处文档陈旧：`api-reference.md` 标题与版本行原为「1.2 / 协议 1.2 / 33 个方法」，
实际已是 1.4 / 44 个方法，一并改正；同时补上此前漏记的 `GetDeliveryFailures`。

**闭环 0 结果**（Cleaner 构建基线切到 1.4）：编译 0 错误 0 警告；
`WENSoundCleaner.Tests` 816 通过、`WENSoundCleaner.UiTests` 238 通过，合计 **1054 通过 0 失败**。
说明 1.2 → 1.4 对 Cleaner 是向后兼容的（它只用到 1.0–1.1 级 API）。
注意：这只证明"能编译能跑"，不证明 Cleaner 用上了 1.4——它的 `ProtocolVersion` 仍是 `"1.0"`。

---

## 15. 闭环 2 落地记录（2026-12-03，Audio Bus 仓库提交 `89d18a9`）

| 项 | 改动 | 验证 |
|---|---|---|
| S2-6 身份错误 | `PlatformIdentity.Kind`：`"Tool"`(6) → `"AudioBus"`(7)。此前 Host 按类型找音频权威时找不到它，`ListApplications` 也会过滤掉 | `Stage6 S6-MOD-006` 输出 `kind=AudioBus`；全仓库静态 357 通过 |
| 协议 1.0 → 1.4 | `ClientProtocolVersion = "1.4"`；注册报文补 `protocolVersion` + `capabilityDeclarations`（声明 `platform.capability.verify`）；方法白名单加 `ReportPluginProbe`；错误码加 `PluginProbeRejected(-32085)` | `S6-STA-004/005` 逐字比对 Platform 1.4 源码通过；`S6-MOD-001` 七键形状通过 |
| S2-1 探测不上报 | `PluginRackViewModel` 在隔离试加载后抛 `PluginProbed` 事件（纯数据，不引用 Integration）；组合根 `App.xaml.cs` 订阅并 fire-and-forget 转发；`PlatformAdapter.TryReportPluginProbeAsync` 不抛异常 | `S6-RUN-001/002` 真实管道握手与线格式通过 |

验收（`WEN_PLATFORM_REPO=E://项目//platform`）：

```
WENAudioBus.slnx                     → 0 错误 0 警告
tools/WenBusVerify/WenBusVerify.csproj → 0 错误（1 条既有 CS8600，非本次改动）
Stage 6（--id S6）                    → 28 通过 / 0 失败 / 2 阻塞
全仓库静态（--static-only）           → 357 通过 / 1 失败 / 2 阻塞
```

三处需要说明的"非我引起"，都做了对照实验而不是嘴上排除：

1. **`S6-RUN-010/011` 阻塞**：本机有正在运行的 WEN 实例，验收器无法再起一份来采样。
   需要退出该实例后重跑；我没有终止用户正在使用的程序。
2. **`V2-5-MIX-012` 失败**：64 轨混音吞吐 19.3x < 50x 阈值。
   用 `git stash` 退回原始代码复跑，**同样失败** → 既有环境性能问题，与本轮无关。
3. **`S6-RUN-012` 曾连续失败**：原始代码 PASS/FAIL/PASS，我的改动 PASS×3，
   属机器负载抖动（我在并行构建）。

### 顺带修掉的验收器缺陷

`tools/WenBusVerify/PlatformMock.cs` 的兼容性判定写死了 `client is "1.0" or "1.5"`，
与真实 Host 的规则（同 major 且不低于最低版本）不一致。客户端一升到 1.4，
**6 个运行时用例集体误报"版本不支持"**，失败信息还长得像产品缺陷。
已改为镜像真实规则（`IsSupportedClientVersion`），以后客户端再升版不会重演。

### 仍缺一次真机联调

平台侧已由 Platform 自己的集成测试证明（`Audio_Bus_Client_Can_Read_Plugin_Capabilities`、
`Plugin_Probe_Report_Raises_Level...`）；Bus 侧由 mock 证明。**唯一没做的**是
"真 Host + 真 Bus 进程"同时运行的联调，因为它需要一个可用的桌面会话、且要退出用户当前实例。

联调步骤（待用户同意后执行）：
1. 启动 `E://项目//platform//src//WEN.Audio.Platform//bin//Debug//net10.0-windows//WEN.Audio.Platform.Host.exe`
2. 启动新构建的 Audio Bus（`E://WEN//WENAudioBus-V3`）
3. 在 Platform 侧 `ListApplications` 应看到 `wen.audio-bus` / `kind=AudioBus` / `capabilityDeclarations` 含 `platform.capability.verify`
4. 在 Bus 里加载一个 VST3，Platform 侧 `GetTool` 的 `host-load` 应从 `Discovered` 变 `Invocable`；
   崩溃插件应停留原等级且 `doesNotSupport` 记下失败原因

---

## 16. 闭环 3 落地记录（2026-12-03，Library 提交 `63e9346`）

只改 `src/vendor/` 与 `WENSoundLibrary.Core/Platform/**`，**未触碰**工作区既有的 16 项 AI 分类改动
（提交前后 `git status` 均为 16 项）。

### 16.1 vendor 1.2 → 1.4 的真实差异面

同步 15 个 `.cs` 后，git 只认 5 个文件有实质变化：

| 文件 | 变化 |
|---|---|
| `WEN.Audio.Contracts/UniversalModel.cs` | `Current` 1.2 → 1.4 |
| `WEN.Audio.Contracts/JsonRpcModel.cs` | 新增 1.3/1.4 的方法常量与 feature 常量 |
| `WEN.Audio.Contracts/FileModel.cs` | 文件身份相关 DTO |
| `WEN.Audio.SDK/PlatformClient.cs` | 新增说明书 / 扫描历史 / 探测上报等方法 |
| `WEN.Audio.Contracts/ToolModel.cs` | **新增文件**（能力说明书全部 DTO） |

其余 10 个文件（`Enums.cs`、`AssetModel.cs`、`TasksModel.cs` 等）在 1.2 与 1.4 之间**逐字相同**——
1.3/1.4 是纯增量。这也解释了为什么 Library 升级后**一行都不用改就能编译**。

### 16.2 改了什么

| 项 | 改动 |
|---|---|
| S2-4 版本落后 | vendor 同步到 1.4；`PlatformConstants` 声明 `platform.capability.read`；`PlatformGateway` 传入 `CapabilityDeclarations` |
| S1-1 断线失聪 | `EventProcessor` 监听 `StateChanged`，回到 `Connected` 时用新 client 重新订阅（重连时网关会重建 client，订阅只挂在旧的上面） |
| S2-2 哈希死等 | 新增 `AssetVersionCreated` 消费：`Version.ContentSnapshot` 为 `Computed` 时用 `Hash` 回填本地指纹 |
| S2-3 静默丢事件 | 见 §16.3（**未按原方案实现**） |

### 16.3 为什么 S2-3 没有按"不 ACK"实现

原方案是：遇到未知事件类型时抛异常，让 SDK 不 ACK，靠重连重投。

这在 Library 里会造成**整条事件流停摆**，机制很具体：

1. 未知事件 `seq=N` 不 ACK → 本地游标停在 `N-1`；
2. 下一条 `seq=N+1` 到达 → `ProcessAsync` 判为"序号缺口" → 进 `_gapBuffer` 等待补拉；
3. 而补拉永远不会发生（游标不动）→ **之后所有事件都进缓冲，一条也不处理**；
4. 用户看到的是"连接正常、但改名/移动/任务完成全都不跟随"，只能重启。

一条未知事件换来全局停摆，代价远大于漏掉它。

实际实现：**推进游标 + 四路可见**（`UnsupportedEventCount` 计数、`LastUnsupportedEventType`、
`IAppLog.Warn`、状态区 `Notice`），并把"已知但刻意不消费"的类型写成显式分支，
让 `default` 只代表"真的不认识"。测试 `UnknownEventType_IsReported_AndDoesNotStallTheStream`
断言的就是这一点：未知事件之后，后续正常事件仍能被处理，`PendingGapCount == 0`。

### 16.4 验收

```
dotnet build WEN-Sound-Library.slnx      → 0 错误
dotnet test                              → Core 311 通过 / Integration 57 通过 / 0 失败 / 2 跳过
```

2 例跳过是 `RealPlatformClosedLoopTests`（需要真实 Platform Host）。
新增 `PlatformV14Tests` 8 例：版本断言、说明书 JSON 解析、重连重订阅、重连前不误订阅、
版本事件回填正/负例、未知事件不卡流、刻意忽略不留噪音。

---

## 17. S1-3 补充取证（2026-12-03，只读，未打开任何数据库写入）

为确认"哪一份是现役库"，查了两处数据根的备份历史与目录内容（仅文件系统层，未执行任何写操作）：

| 位置 | Database | Backup | 结论性迹象 |
|---|---|---|---|
| `E://WEN Sound Cleaner Data`（程序默认） | `wensoundcleaner.db` 68 KB、v3、**0 行** | **空**（2026-10-31 20:05 建） | 只被打开过一次，之后没有任何活动 |
| `E://项目//WEN Sound Cleaner\data` | `wensoundcleaner.db` 355 MB、v2、**537,953 行** | 两份大备份：`v1-20261002`（370 MB）、`v2-before-assetmap-20261030`（372 MB） | 真实素材库；迁移到 v3 前做过备份 |

**推断**：真实库仍在项目目录下，数据根从未搬到默认位置。按当前代码（`AppPaths.DefaultDataRoot` 是 `const`、
无环境变量或参数覆盖），**程序启动只会打开那个 0 行的空库**——用户看不到自己的 53 万条素材。

`v2-before-assetmap-20261030` 这个文件名说明"给真实库加 FileAssetMap（v3）"这件事曾被启动过，
但项目库现在仍是 v2，说明那次迁移没有落到这份库上（可能迁的是副本，或迁移后回退了）。
这一点**未经验证**，只是文件名与 user_version 的矛盾，写在这里以免后续被当成已确认事实。

### 建议的处置（**需用户明确同意后才执行**）

1. 退出 Cleaner；
2. 把两份 DB 各复制一份到带日期的备份目录（不做原地覆盖）；
3. 把项目库复制到 `E://WEN Sound Cleaner Data\Database\wensoundcleaner.db`；
4. 启动 Cleaner，让它自己跑 v2 → v3 迁移（它会先建 pre-migration 备份）；
5. 验收：`Libraries = 5`、`Files = 537,953`、`FileAssetMap` 存在且 `PRAGMA user_version = 3`。

**替代方案**（更干净但需要改代码）：给 `AppPaths` 加数据根覆盖（环境变量或配置文件），
不再依赖 `const`。这会落在闭环 4 的改动面里，需要单独确认。

---

## 18. 闭环 4 落地与 S1-3 迁移执行记录（2026-12-03）

### 18.1 闭环 4（Cleaner 提交 `6b19709`）

| 项 | 改动 |
|---|---|
| S1-4 | `FileAssetMap` 去掉到 `Files` 的外键与 `ON DELETE CASCADE`；同时改掉了一段"必须级联、否则留孤儿"的旧注释（两种解释同时存在比没有注释更糟） |
| S1-5 | 建资产后补 `BindAssetFile`；移动/改名走"查身份 → 补绑 → Move"；`FileMissing` 用 `SetAssetFileState` 上报并按卷在线状态区分 `Missing` / `OfflineVolume` |
| 协议 | `ProtocolVersion` 改为跟随 `ProtocolVersions.Current`（1.4），声明 `platform.capability.read` |
| S3-7 | `AppPathsTests` 不再断言 `E://` 盘符，改为断言相对数据根结构 |

```
dotnet build WEN-SoundCleaner.slnx -t:Rebuild  → 0 错误 0 警告
dotnet test                                    → Core 821 通过 / UI 238 通过 / 0 失败
```

**三条旧测试被反转或改写，理由都写进了代码**（不是为了过测试而放宽）：

1. `FileAssetMap_HasForeignKeyCascade_ToFiles` → `..._HasNoForeignKey_SoIdentityOutlivesTheFile`：
   原断言"删文件必须级联删映射"，与"身份不可丢失"冲突，方向反了。
2. `C10_ProtocolConstants_AreExactlyTheFrozenOnes`、`DefaultIntegrationOptions_AreDisabled`：
   原断言写死 `"1.0"`，改为断言"等于契约当前版本"——仍能抓住"自己发明版本号"，但不会再锁死在旧版本上。

**反向验证**：把 CASCADE 加回 DDL，两条 S1-4 测试立即失败（2 失败 / 3 通过）；改回后全绿。
证明新测试不是空转。

### 18.2 S1-3 迁移执行（按用户授权，全程 E 盘）

```
备份（哈希核验通过）
  E://WEN Sound Cleaner Data\Backup\s1-3-migration-20261203\
    empty-v3-original.db          69,632 B      a5aa96eb…
    project-v2-537k-original.db  372,097,024 B  675ebc9b…
覆盖
  project-v2-537k-original.db → E://WEN Sound Cleaner Data\Database\wensoundcleaner.db
  （覆盖后哈希仍为 675ebc9b…，与源一致）
启动新版 Cleaner 触发 v2 → v3 迁移
```

迁移后只读校验（真实输出）：

```
PRAGMA integrity_check                    → ok
PRAGMA user_version                       → 3
SELECT COUNT(*) FROM Files                → 537953
PRAGMA foreign_key_list(FileAssetMap)     → (空)
SELECT COUNT(*) FROM FileAssetMap         → 537953
Libraries / Operations                    → 5 / 142
```

**项目目录里的原件未改动**：迁移前后 sha256 均为 `675ebc9b…`。

### 18.3 迁移过程中的两个观察（不是缺陷，但要知道）

1. **Cleaner 的迁移没有自动备份**。`DatabaseService` 里搜不到任何备份逻辑，
   `Backup/` 下迁移后也没有新文件——这次能安全回退，靠的是 §18.2 手工做的那两份。
   与 Platform 的"迁移前强制备份"不是一回事，不要混为一谈。
2. 项目目录里那个 `wensoundcleaner-v2-before-assetmap-20261030.db` 的名字暗示"迁 v3 前备份过"，
   但代码里没有任何地方生成这种命名。来源不明（可能是早先的脚本或人工），**不要当成机制存在**。

### 18.4 闭环 5 需要的上下文

**handoff 文档全部落后，与 1.4 不对齐：**

| 文档 | 声称基线 |
|---|---|
| `AudioBus_Integration_Spec.md` | Platform **1.1** |
| `DeepSeek_Cleaner_Integration_SOP.md` | Platform **1.0** |
| `Step5_Library_Integration_Spec.md` | Platform **1.0** |
| `ThirdParty_Integration_Guide.md` | Platform **1.0** |

四份都需要：协议版本、方法清单（43 → 44）、能力声明要求（`platform.capability.*`）、
以及本次新接入的 `SetAssetFileState` / `BindAssetFile` / `MoveAssetFile` / `ReportPluginProbe` 的用法。
SOP 里"对象项目 `E://WorkBuddy Ai\SoundCleaner\`"这条路径已失效，要改成实际路径。

**四仓库 Git 状态（截至 2026-12-03 13:40）：**

| 仓库 | HEAD | 工作区 | 未推送 | 其中属于本轮 |
|---|---|---:|---:|---|
| Platform | `12cf927` | 干净 | 7 | 7 |
| Audio Bus | `89d18a9` | 干净 | 7 | **1** |
| Library | `63e9346` | 16 项（AI 改动） | 4 | **1** |
| Cleaner | `6b19709` | 干净 | 1 | 1 |

⚠️ **推送前必须知道**：Audio Bus 那 7 个里只有 1 个是本轮的，另外 6 个是更早的本地提交；
Library 的 4 个里有 3 个是 v8/v9/v10 的既有工作。推这两个仓库等于**替别人发布他们的提交**，
需要明确授权，不能顺手推。

---

## 19. 生态模块与路径改造落地（2026-12-03，Platform `809a2b3` / Cleaner `7060dfa`）

### 19.1 WEN 音频生态（Platform）

新增 `EcosystemModel.cs`：`ProductManifest`（16 项字段）、`ProductCapabilitySpec`、
`EcosystemRelation`（数据流 / 能力流分离）、`EcosystemSnapshot`、静态登记表 `EcosystemRegistry`。

协议 44 → **47** 个方法：`GetEcosystemSnapshot` / `ListProducts` / `GetProductManifest`，
新增错误码 `PRODUCT_NOT_FOUND(-32086)`，`ProtocolFeatures.AudioEcosystem` 进入 `All`。
读取路径贯通 Service → Handler → SDK → `CatalogInspector ecosystem`。

**三处偏离方案，都是有意的：**

1. **产品版本不写 `"1.4.0"`**。1.4 是协议版本，不是产品版本；照抄会让登记表从第一天起就是假数据。
   已改用各仓库真实版本：Cleaner `1.0.1`、Library `1.0.2`、AudioBus `3.0.32`、Platform `ProtocolVersions.Host`。
2. **`ProtocolFeatures.AudioEcosystem` 必须进 `All`**。方案只加了常量没进列表，
   客户端就探测不到这条能力，等于白加。
3. **测试写 4 例而不是 2 例**。多出的两例分别钉"未启动产品必须是 Offline 而不是消失"
   和"只读性（读三次结果一致）"——这两条是最容易被后续改动破坏的。

`CatalogInspector ecosystem` 实跑输出（277 项外部能力）：

```
[自有产品] 5 项
  wen.sound-cleaner    1.0.1          Integrated         Offline
  wen.sound-library    1.0.2          Integrated         Offline
  wen.sound-designer   0.0.0-planned  PendingIntegration PendingIntegration
  wen.audio-bus        3.0.32         Integrated         Offline
  wen.audio-platform   1.4.0          Integrated         Online

[本机外部创作能力] 277 项：Application 162 / Vst3Plugin 65 / CliTool 24 / Preset 21 / Vst2Plugin 4 / Sdk 1
```

**关于 Sound Designer**：磁盘上确实没有代码库（`E://项目`、`E://WEN`、`D://`、用户目录均已搜过）。
另外，Platform 既有文档里的 "Sound Designer" 是**用户角色**（音效设计师），不是产品名；
登记时已改用产品 ID `wen.sound-designer` 并在定位里写明"尚未建库"，避免两种含义混用。

### 19.2 Cleaner 数据根解析

`AppPaths` 增加 `ResolveDefaultDataRoot()`，优先级：环境变量 → E 盘（沿用既有行为）→
第一个非系统盘 → 最后才降级 LocalApplicationData。本机仍解析为
`E://WEN Sound Cleaner Data`（测试断言不变）。

`AppPathsTests` 同步改为断言**规则**而不是本机盘符：原来写死 `E://WEN Sound Cleaner Data`，
在没有 E 盘的机器上只会误报，而这种"只在本机成立"的测试比没有测试更糟。

### 19.3 验收与推送

```
Platform：0 错误 0 警告；215 例全通过（211 + 生态 4 例）；CLI ecosystem 输出正常
Cleaner ：0 错误 0 警告；821 + 238 = 1059 例全通过
```

推送日志：

```
Platform  cb4ec0b..809a2b3  master -> master      （10 个提交）
Cleaner   e0b980f..7060dfa  main   -> main        （2 个提交）
```

**一个环境事实**：`~/.ssh/wen_platform_ed25519` 是**只授权 Platform 仓库的 deploy key**，
推到 Cleaner 时会报 `Permission to WEN-jx/WEN-Sound-Cleaner.git denied to deploy key`；
Cleaner 走 HTTPS 首次失败（连接中断），重试成功。换机器时要记得这一点。

**仍未推送**：Audio Bus（7 个，其中 6 个非本轮）、Library（4 个，其中 3 个非本轮）。
推这两个仓库等于替别人发布他们的提交，需单独授权。

---

## 20. 四仓库大版本发布（2026-12-03）

| 仓库 | 版本 | 提交 | 标签 |
|---|---|---|---|
| WEN Audio Platform | 1.4.0 → **2.0.0** | `671a534` | `v2.0.0` |
| WEN Sound Cleaner | 1.0.1 → **2.0.0** | `278496a` | `v2.0.0` |
| WEN Sound Library | 1.10.0(产品 1.0.0) → **2.0.0** | `813e6e2` | `v2.0.0` |
| WEN Audio Bus | 3.0.32 → **4.0.0** | `3fc706e` | `v4.0.0` |

**协议版本一律没动**：仍是 `Current = 1.4` / `MinClient = 1.0`。升的是产品版本。
Platform 的 `ProtocolVersions.Host` 改为 `2.0.0`（即 `GetPlatformInfo` 的 `hostVersion`），
与协议版本分开标注——README 与 api-reference 现在写「发行版本 2.0.0 ｜ 协议 1.4」。

### 20.1 顺带修掉的两处"写死版本号"测试

- Library `BackupServiceTests`：断言备份清单里 `AppVersion == "1.0.0"` → 改为断言
  `PlatformConstants.AppVersion`。写死意味着每次发版都得改测试，而发版时最不该分心的就是改测试。
- Audio Bus：补了 `docs/release/V4-Release-Notes.md`。发布目录里此前只有 V3 的说明，
  发 4.0.0 却没有任何说明，是文档漏洞。

### 20.2 Audio Bus 推送时遇到的分叉（重要操作知识）

首次 `git push --tags` 被拒：远程 `v3` 有 2 个本地没有的提交，且 `v3.0.29` 标签与远程冲突。

排查结论：那 2 个提交与本地的 `c5c886c`、`9138129` 是**同一改动的重写版本**
（`git log --cherry-mark` 全部标 `=`），说明上游历史被 rebase/重新提交过。

处理方式（**没有强推分支**）：

```
git rebase origin/v3      → 自动跳过 2 个重复提交，本地 6 个提交线性接在远程之后
git push origin HEAD:v3   → 6747e2a..3fc706e（普通推送）
git tag -f v4.0.0         → 标签移到 rebase 后的发布提交 3fc706e
git push --force refs/tags/v4.0.0   （只强推这一个本小时刚建的标签）
git tag -d v3.0.29        （本地重复标签，远程已有对应版本）
```

第 4 步是唯一带强制的动作，且只作用于刚创建的标签——不是分支历史。
若下次再遇到"远程比本地多提交"，先跑 `git log --cherry-mark --left-right origin/X...HEAD`
判断是"真的别人写了新东西"还是"同一改动换了 SHA"，再决定合并还是 rebase。
