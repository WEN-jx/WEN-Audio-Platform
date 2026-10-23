# Stage 1：行业标准与开源项目研究报告

**日期：** 2026-10-12 ｜ **范围：** 仅对 WEN Audio Platform 1.0 有决策价值的内容；结论明确，不做开放式研究。

---

## 1. OpenAssetIO

### 1.1 它是什么

OpenAssetIO 是 Academy Software Foundation 托管的开放标准，面向 VFX/动画/游戏生产管线。核心抽象（已从官方文档与仓库核实）：

- **Entity Reference**：资产的逻辑引用字符串（形如 `bal:///my_asset`），**不包含物理路径**。路径、版本、可用表示形式由 Manager 在"解析（resolve）"时按当前环境动态给出。
- **Host / Manager**：Host（DCC 工具、Maya/Houdini 等）通过统一 API 与 Manager（生产资产库，如 ShotGrid/FTrack 适配层）交互；Manager 插件负责实体属性存取。
- **Trait（特性）**：以"特性包"形式附加属性（如 `locatableContent`、`versionedContent`），调用方按需请求最小特性集。未注册特性不猜、不扔。
- **Publishing / Relationship Queries**：发布新版本、查询实体关系。

### 1.2 技术画像（对 C#/.NET 的影响）

- 官方实现为 **C++ 核心 + Python 绑定**（Apache 2.0）。
- **没有官方 .NET/C# 绑定**；采用它意味着为 C# WPF 桌面应用引入 C++/Python 运行时依赖或自建绑定层。
- 项目成熟度：面向专业生产管线，生态围绕 VFX 工具，本地单机桌面音频场景不是其目标。

### 1.3 决策（见 ADR-001）

1. **不整体采用。** 对 Windows 本地音频工具是过度依赖。
2. **借鉴三点概念：**
   - Entity Reference ↔ 我们的 **Asset ID**（路径无关的逻辑身份）；
   - 按需解析 ↔ 我们的 **ResolveAsset / GetAssetLocation**（身份 → 当前位置动态解析）；
   - 特性化属性 ↔ 我们的**可扩展元数据 + 字段所有权**（未知字段不许删除、来源必须标记）。
3. **未来提供 WEN→OpenAssetIO Adapter**（V2+，面向 VFX 管线接入），1.0 仅在数据模型中保留兼容字段位。

## 2. OpenTimelineIO（OTIO）

### 2.1 它是什么

- Academy Software Foundation 项目，**剪辑时间线交换格式 + API**（Python 实现，C++ 库）。
- 对象模型：Timeline → Track → Clip/Transition/Marker；Clip 通过 **MediaReference** 引用外部媒体（支持 `MissingReference`）。
- 序列化：`otio_json` 为规范无损序列化；适配器（adapters）支持AAF/EDL/FCPXML 等时间线格式。
- **Media Linker** 机制：把 Clip 的引用"链接"到实际媒体——与我们的资产解析思想同构。

### 2.2 决策（见 ADR-002）

1. **1.0 不集成 OTIO，不引入其依赖**（Python/C++ 运行时与本地场景不匹配）。
2. **借鉴 `MediaReference` 概念**：我们的 AssetReference（Asset ID + 解析后的 Location）就是轻量版。
3. **未来 Timeline Interchange Adapter**（V2+）：把 WEN 资产/任务导出为 OTIO JSON 的 MediaReference；若 DAW/剪辑软件（含剪映）支持导入，即可实现"素材引用进时间线"。

## 3. Universal Category System（UCS）

### 3.1 它是什么（已核实官网）

- 公有领域（public domain）的音效分类倡议（Tim Nielsen、Justin Drury、Kai Paquin 等）。
- 提供统一分类清单与 **CatID 命名法**（如 `AIRBlow`、`WOODCrea`、`ANIMLDom`…当前版本 8.2.1，2024-01 修订）。
- 目标：文件名结构统一、检索一致、库维护省心。

### 3.2 决策（见 ADR-003）

1. **不强制 UCS**：用户不用 UCS 也能完整使用 Platform（宪法要求）。
2. **内建可选 UCS 目录**：1.0 在 Contract Package 中附带 UCS CatID 列表文件（从公开清单整理的常用子集，标注版本），Library 可据此做"分类建议"。
3. **来源区分**：UCS 推断结果写入元数据时标记 `CategorySource = Imported/AI`，与 `UserConfirmed` 分离；用户确认后升级为 `User`，自动扫描不得覆盖。

## 4. GitHub 项目研究

| 项目 | 是什么（核实来源） | 与 WEN 架构适配结论 |
|---|---|---|
| **OpenAssetIO** | 上述 | 概念借鉴，不采用实现 |
| **OpenTimelineIO** | 上述 | 概念借鉴，未来 Adapter |
| **OWMB**（samplaman/owmb） | JUCE 开源 WAV 媒体浏览器，VST3 + 独立程序，异步扫描、标签推断 | 验证"插件内浏览媒体"是真实需求模式；C++/JUCE 生态。**不采用代码**；其"宿主-浏览"交互是 AAX/插件接入的参考形态 |
| **JucyAudio**（gersonkurz/jucyaudio） | JUCE 开源音频播放/混音编辑/库管理，macOS+Win | 库管理功能面参考；与 WEN 定位重叠但无身份/多应用协作层。**不采用** |
| **Conservatory**（VirInvictus） | "音频界的 Calibre"：**数据库为唯一真相，自动把文件整理进规范目录树** | ⚠️ 与 WEN 宪法**根本冲突**：Conservatory 以数据库为中心重排物理文件；WEN 要求 Platform 不擅自移动/重命名文件，物理整理由 Cleaner 显式执行。**不采用，明确区分** |
| **samplemgr**（oletizi） | 实验性终端音频库管理器 | 无参考价值，不采用 |

**共性观察：** 现有开源工具要么"以库为中心重排文件"（Conservatory），要么"单宿主插件"（OWMB/JucyAudio），**没有一个提供"跨应用资产身份 + 事件 + 任务交接"基础设施**——这正是 WEN Audio Platform 的差异化定位，市场空白确认。

## 5. 本地关键技术决策依据（前置于实现）

| 技术点 | 结论 | 理由 |
|---|---|---|
| Windows Named Pipes vs Localhost HTTP | **Named Pipes**（ADR-004） | 无端口冲突、内核 ACL（PipeSecurity 可限当前用户）、开销低、单机语义干净；HTTP 留给未来跨机/跨语言场景 |
| JSON-RPC over Pipe vs 二进制协议 | **JSON-RPC 2.0 + 换行分隔帧**（ADR-004） | 可调试、语言无关、SDK 友好；压测基准内性能足够（万级事件） |
| SQLite WAL | **采用**（ADR-005） | 单写入者协调简单；WAL 多读者不阻塞；Cleaner 已用 Microsoft.Data.Sqlite，团队有经验；不强制其他应用直连该库（事件日志+API 是公共面） |
| JSON Schema | **契约描述用 JSON Schema Draft 2020-12** | 语言无关契约校验，Contract Tests 有判据 |
| Protobuf | **不采用** | 引入代码生成与二进制调试复杂度，本地场景无收益 |
| UUID 版本 | **UUIDv7（时间有序）**（ADR-006） | 索引局部性好、可按时间排序、免协调生成 |
| 哈希算法 | **SHA-256**（Cleaner 已有，直接对齐） | Content ID 与 Cleaner FileHash 兼容，无需重新理论化 |

## 6. Stage 1 结论：冻结 1.0 基础契约

**冻结清单（1.0 不再变更，变更需 ADR 增补）：**

1. 身份：Asset ID = UUIDv7；Content ID = `sha256:` + 64 位十六进制 + 算法版本字段。
2. 通信：Named Pipe `\\.\pipe\WEN.Audio.Platform.<version>`，JSON-RPC 2.0，帧 = 单行 JSON + `\n`。
3. 存储：Platform 自有 SQLite（WAL），事件溯源 + 资产投影；Cleaner/Library **不直连**。
4. 事件：持久化 Event Log（Sequence 单调递增）+ 幂等键 + 消费者 ACK；至少一次投递 + 消费者幂等 = 效果上恰好一次。
5. 任务：Task 生命周期状态机（10 状态，合法转换集合固定），跨应用交接经 Task API。
6. 安全：应用注册表 + 每进程令牌 + PipeSecurity 限当前用户；破坏性操作需显式 scope + 用户确认（宪法）。
7. 版本：Protocol/Contract/Schema 三版本号分离；数据库 user_version 由迁移器管理。
