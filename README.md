# WEN Audio Platform 2.0

> **发行版本 2.0.0 ｜ 通信协议 1.4（最低客户端 1.0）**
>
> WEN 音频生态的统一基础设施：**身份体系、数据标准、事件机制、任务交接、SDK**，
> 以及 1.3 起新增的**本机能力说明书**（发现 → 登记 → 验证 → 对外读取）。
> 1.1 起提供**通用域接口**：Cleaner / Library 使用 `wen.audio.asset`，Audio Bus 使用
> `wen.audio.bus`，平台只传递对象引用，不强迫非资产域使用 Sound Asset ID。
> 1.2 增补：公共文件身份（FileId / LocationId，重命名不再丢身份）、任务参与方授权、
> 事件投递有限重试与失败可见、迁移前强制备份。
> **1.3 增补**：本机能力说明书——扫描已装软件/VST3/VST2/预设/音源库/CLI/本地模型/SDK，
> 统一成带**调用方式、验证等级、风险等级、已知限制**的结构化说明书，
> 让 Sound Designer 不必自己研究"电脑里装了什么"。
> **1.4 增补**：增量扫描（279 条约 3 s → 0.44 s）、扫描变化记录、音源库根目录管理与
> **库/素材目录分类**、CLI 双探测（版本 + 帮助 + 稳定性）、以及
> **插件探测上报**——由 Audio Bus 这类有隔离宿主的组件上报，Platform 只记账。
> **1.4 生态增补**：自有产品登记（`ProductManifest`，16 项结构化字段）、能力规范与
> **数据流 / 能力流**分离的生态关系；`GetEcosystemSnapshot` / `ListProducts` /
> `GetProductManifest` 三个只读方法，`CatalogInspector ecosystem` 可直接查看。
> 尚未建库的产品（当前是 `wen.sound-designer`）登记为 `PendingIntegration`，不冒充已接入。
> 首批接入：WEN Sound Cleaner、WEN Sound Library、WEN Audio Bus；未来：AAX 插件、Pro Tools/DAW、剪映、第三方。

## 宪法（20 条摘要，全文见交付报告）

1. Platform 是基础设施，不是功能产品；2. Cleaner 与 Library 双向协作但互不依赖；
3. **资产身份不可丢失**（Asset ID 与路径无关）；4. **原始文件保护**（Platform 不擅自动文件）；
5. 现有 Cleaner 保护（不推倒重写）；6. 不过度设计；7. 测试不得污染真实库；8. 不虚报
（区分已实现/已测试/待联调）。

## 架构一句话

Named Pipe + JSON-RPC 2.0 单实例 Host ｜ SQLite WAL + 事件溯源（events 表为事实源）｜
UUIDv7 Asset ID / FileId / LocationId + sha256 Content ID ｜ 至少一次投递 + 有限重试 + 消费者幂等 +
LoopGuard 因果链防循环 ｜ 任务按参与方授权 ｜ 能力说明书五级验证 + 六档风险。

## 本机能力说明书（1.3 主线）

Platform 默认是**一部说明书**，只在主动扫描/验证时才干活。它不执行工具、不转发调用。

| 能做 | 不能做（如实） |
|------|----------------|
| 扫出本机装了哪些软件、插件、预设、音源库、模型、CLI、SDK | 不知道插件加载后是什么声音 |
| 给出每个能力的调用方式、验证等级、风险等级、限制 | 不加载插件（由 Audio Bus 隔离宿主探测后上报） |
| 增量扫描：目录没变就跳过，并记录每次变化 | 没有 `Controllable` 等级的真实样本 |
| 区分"音源库"与"素材目录"（前者宿主能加载） | 不索引库里的每条声音（那是 Library 的职责） |
| 重装换盘不换身份；消失只标 Missing 不删记录 | 不代理工具调用 |

实测（本机）：**279 条**——162 软件 / 65 VST3 / 24 CLI / 21 预设集 / 4 VST2 / 2 素材目录 / 1 SDK。
首次深度扫描 2.9–4.9 s，**增量重扫 0.44 s**（跳过 20 个未变化作用域，6.5–10×）。
详细规范：`docs/Spec/tool-catalog.md`；决策记录：`docs/ADR/ADR-015-capability-catalog.md`。

详细架构：`docs/Architecture/architecture.md`；决策记录：`docs/ADR/ADR-001..014`。
**实现状态对照（文档说的 vs 代码里有的）**：`docs/Spec/implementation-status.md`。
通用接口规范：`docs/Spec/universal-interface.md`。

## 目录结构

```
WEN-Audio-Platform/
├── src/                          # 8 个源码项目（编译 0 错误；NU1900 为离线取不到 NuGet 漏洞库的告警）
│   ├── WEN.Audio.Contracts/      # 契约：身份/模型/事件/任务/JSON-RPC/错误码（冻结）
│   ├── WEN.Audio.Storage/        # SQLite WAL、事件溯源、投影存储、迁移器
│   ├── WEN.Audio.Security/       # 令牌注册、方法→能力授权、管道 ACL
│   ├── WEN.Audio.Events/         # 事件工厂、LoopGuard、派发器（推送/ACK/补拉）
│   ├── WEN.Audio.Tasks/          # 任务管理器 + 状态机校验
│   ├── WEN.Audio.Protocol/       # PlatformServices + JSON-RPC 分发 + 管道服务器
│   ├── WEN.Audio.Platform/       # Host 组装与入口（--data-dir/--idle-minutes/--verbose）
│   ├── WEN.Audio.SDK/            # C# 客户端 SDK（连接注册/38 API/事件订阅/自动补拉）
│   └── WEN.Audio.Discovery/      # 能力发现：扫描器 + 增量签名 + 音源库分类 + 插件探测记账
├── fixtures/WEN.Audio.Fixtures/  # 合成 WAV 生成器 + 夹具库（禁碰真实库）
├── tools/                        # 互操作工具链（见下）
├── tests/                        # 9 个测试项目
├── docs/                         # Architecture / ADR / Spec
├── handoff/                      # Cleaner 施工单、Library 接入规范、第三方指南
└── reports/                      # 测试与性能报告
```

## 工具链（Interoperability Kit）

| 工具 | 用途 |
|------|------|
| `MockLibrary` | 模拟 Library：扫描→确认重命名→User 元数据→CreateTask→等 TaskCompleted→7 项一致性验证→JSON 报告 |
| `MockCleaner` | 模拟 Cleaner：轮询任务→by-extension 整理→逐项 Operation→CompleteTask |
| `MockAudioBus` | 模拟 Audio Bus：`wen.audio.bus` 域、无 Asset ID 的领域事件 + 领域任务 |
| `ThirdPartyClient` | 第三方只读接入 + 能力边界负向验证 |
| `EventSimulator` | 四场景：duplicate-idempotency / consumer-offline / event-loop-guard / out-of-order-ack |
| `TestRunner` | 一键编排 Host→夹具→E2E→模拟器→第三方→汇总报告 |
| `CatalogInspector` | 不经 Host 直接跑发现：`scan` / `list` / `verify` / `history` / `library` / `diag` |

## 快速开始

```bash
# 构建（dotnet 在 C:\Program Files\dotnet，不在 PATH）
"C:\Program Files\dotnet\dotnet.exe" build WEN-Audio-Platform.slnx

# 全量测试
"C:\Program Files\dotnet\dotnet.exe" test WEN-Audio-Platform.slnx --no-build

# 启动 Host
src/WEN.Audio.Platform/bin/Debug/net10.0-windows/WEN.Audio.Platform.Host.exe --data-dir E:\Temp\wen-platform

# 端到端（自动起 Host、生成夹具、跑 MockLibrary→MockCleaner→模拟器→第三方→MockAudioBus）
tools/TestRunner/bin/Debug/net10.0/TestRunner.exe all

# 扫一遍本机能力并导出说明书（不启动 Host）
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe scan --data E://Temp//wen-catalog --json E://Temp//catalog.json
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe list --data E://Temp//wen-catalog --kind vst3plugin
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe diag   # 发现结果为 0 时先看这里
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe library --add "E://音源库" --label 主音源库
tools/CatalogInspector/bin/Debug/net10.0-windows/CatalogInspector.exe history --limit 5
```

## 规范文档（实现以代码为准）

- `docs/Spec/universal-interface.md` 通用域接口（应用身份/域/能力声明/对象引用/领域事件/领域任务）
- `docs/Spec/data-model.md` 数据模型与不变量
- `docs/Spec/event-protocol.md` 事件协议（信封/19 类事件/投递语义/重试与失败记录/LoopGuard）
- `docs/Spec/task-protocol.md` 任务交接协议（8 方法/授权模型/端到端时序/失败路径）
- `docs/Spec/error-codes.md` 错误码清单（标准码 + -32001..-32071 平台码）
- `docs/Spec/state-machines.md` 资产/任务/哈希/位置/操作/连接状态机
- `docs/Spec/api-reference.md` 47 个协议方法参考 + 能力授权表
- `docs/Spec/schema.md` SQLite v5 schema（21 表）+ 迁移规则与迁移前备份
- `docs/Spec/tool-catalog.md` 本机能力说明书（对象类型/五级验证/六档风险/身份/音源库分类/增量/探测协作）
- `docs/Spec/implementation-status.md` 实现状态对照（已实现/仅接口/未实现，附代码依据）
- `docs/Reference/open-source-backing.md` 开源实现背书（StreamJsonRpc / MediaStore / beets / outbox / 迁移惯例 与本平台的逐项对照）

## 接入文档

- `handoff/DeepSeek_Cleaner_Integration_SOP.md` Cleaner 施工单（基于实测 schema：3 表 7 索引、537,953 行）
- `handoff/Step5_Library_Integration_Spec.md` Library 接入规范
- `handoff/ThirdParty_Integration_Guide.md` 第三方接入指南

## 报告

- `reports/test-run-report.md` 全量测试 + E2E 结果
- `reports/performance-results.md` 性能基准（中量级可复现）
- `reports/final-acceptance-report.md` 对照验收清单的最终报告（1.2）
- `reports/capability-catalog-acceptance.md` 能力说明书十项验收（1.3，真实环境与夹具分开）
- `reports/capability-catalog-1.4-acceptance.md` 增量扫描 / 音源库 / 插件探测 / 跨模块读取（1.4）

## 已知限制（如实，详见 `docs/Spec/implementation-status.md`）

**能力说明书**

- VST3/VST2 的加载、参数读取、音频处理三级验证**通道已建好但无人上报**：
  `ReportPluginProbe` 可用，Audio Bus 侧尚未接入，本机 69 个插件全部停在 `Discovered`。
- 没有任何工具达到 `Controllable` 等级；`Invocable` 只有实测 `--version` 成功的 CLI 工具。
- 增量扫描按容器签名判定，只改内容且不改 mtime 的场景（极少）会漏。
- 预设按目录登记（单个预设不成条）；音源库只认标准库描述文件，非标准布局需 `extraRoots`。
- CLI 扫描跳过批量工具链目录（`usr/bin`、VS、Windows Kits、Android SDK 等），实测本机跳过 551 个 exe。
- 中缀版本号不规格化（`RX 11 Audio Editor` 保留 11），跨大版本升级会表现为"新增 + 消失"。

- 无 Fingerprint / 音频 PCM 哈希：Platform 只接受应用上报的字节级 SHA-256，自己不算哈希、不读文件。
- 无 Package（素材包）实体；包级关系暂由 `asset_relationships` + 应用侧数据表达。
- `libraryIds` / `categoryId` 过滤按 document 原文 LIKE 实现，非索引加速。
- 无恰好一次投递、无死信自动重放；投递失败可查但不自动补发。

- 单 Host 单机单实例（ADR-009）；Windows-only（Named Pipe）。
- 测试结论受本机硬件稳定性影响（SoundCleaner 记载的蓝屏史）：大规模 IO 压测未做，
  采用中量级可复现基准，已如实记录于性能报告。
- Cleaner 真实接入为施工单，尚未在 Cleaner 代码库实施（Stage 5 待联调）。
