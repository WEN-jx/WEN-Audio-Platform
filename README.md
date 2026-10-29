# WEN Audio Platform 1.2

> WEN 音频生态的统一基础设施：**身份体系、数据标准、事件机制、任务交接、SDK**。
> 1.1 起提供**通用域接口**：Cleaner / Library 使用 `wen.audio.asset`，Audio Bus 使用
> `wen.audio.bus`，平台只传递对象引用，不强迫非资产域使用 Sound Asset ID。
> **1.2 增补**：公共文件身份（FileId / LocationId，重命名不再丢身份）、任务参与方授权、
> 事件投递有限重试与失败可见、迁移前强制备份。
> 首批接入：WEN Sound Cleaner、WEN Sound Library、WEN Audio Bus；未来：AAX 插件、Pro Tools/DAW、剪映、第三方。

## 宪法（20 条摘要，全文见交付报告）

1. Platform 是基础设施，不是功能产品；2. Cleaner 与 Library 双向协作但互不依赖；
3. **资产身份不可丢失**（Asset ID 与路径无关）；4. **原始文件保护**（Platform 不擅自动文件）；
5. 现有 Cleaner 保护（不推倒重写）；6. 不过度设计；7. 测试不得污染真实库；8. 不虚报
（区分已实现/已测试/待联调）。

## 架构一句话

Named Pipe + JSON-RPC 2.0 单实例 Host ｜ SQLite WAL + 事件溯源（events 表为事实源）｜
UUIDv7 Asset ID / FileId / LocationId + sha256 Content ID ｜ 至少一次投递 + 有限重试 + 消费者幂等 +
LoopGuard 因果链防循环 ｜ 任务按参与方授权。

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
│   └── WEN.Audio.SDK/            # C# 客户端 SDK（连接注册/33 API/事件订阅/自动补拉）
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
```

## 规范文档（实现以代码为准）

- `docs/Spec/universal-interface.md` 通用域接口（应用身份/域/能力声明/对象引用/领域事件/领域任务）
- `docs/Spec/data-model.md` 数据模型与不变量
- `docs/Spec/event-protocol.md` 事件协议（信封/19 类事件/投递语义/重试与失败记录/LoopGuard）
- `docs/Spec/task-protocol.md` 任务交接协议（8 方法/授权模型/端到端时序/失败路径）
- `docs/Spec/error-codes.md` 错误码清单（标准码 + -32001..-32071 平台码）
- `docs/Spec/state-machines.md` 资产/任务/哈希/位置/操作/连接状态机
- `docs/Spec/api-reference.md` 33 个协议方法参考 + 能力授权表
- `docs/Spec/schema.md` SQLite v3 schema（12 表）+ 迁移规则与迁移前备份
- `docs/Spec/implementation-status.md` 实现状态对照（已实现/仅接口/未实现，附代码依据）
- `docs/Reference/open-source-backing.md` 开源实现背书（StreamJsonRpc / MediaStore / beets / outbox / 迁移惯例 与本平台的逐项对照）

## 接入文档

- `handoff/DeepSeek_Cleaner_Integration_SOP.md` Cleaner 施工单（基于实测 schema：3 表 7 索引、537,953 行）
- `handoff/Step5_Library_Integration_Spec.md` Library 接入规范
- `handoff/ThirdParty_Integration_Guide.md` 第三方接入指南

## 报告

- `reports/test-run-report.md` 全量测试 + E2E 结果
- `reports/performance-results.md` 性能基准（中量级可复现）
- `reports/final-acceptance-report.md` 对照验收清单的最终报告

## 已知限制（如实，详见 `docs/Spec/implementation-status.md`）

- 无 Fingerprint / 音频 PCM 哈希：Platform 只接受应用上报的字节级 SHA-256，自己不算哈希、不读文件。
- 无 Package（素材包）实体；包级关系暂由 `asset_relationships` + 应用侧数据表达。
- `libraryIds` / `categoryId` 过滤按 document 原文 LIKE 实现，非索引加速。
- 无恰好一次投递、无死信自动重放；投递失败可查但不自动补发。

- 单 Host 单机单实例（ADR-009）；Windows-only（Named Pipe）。
- 测试结论受本机硬件稳定性影响（SoundCleaner 记载的蓝屏史）：大规模 IO 压测未做，
  采用中量级可复现基准，已如实记录于性能报告。
- Cleaner 真实接入为施工单，尚未在 Cleaner 代码库实施（Stage 5 待联调）。
