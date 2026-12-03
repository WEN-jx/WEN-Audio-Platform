# 本机能力说明书（Capability Catalog）

> 版本：Platform 1.4 ／ 协议 1.4 ／ Schema 5
> 状态：实现以代码为准；本文档描述**已实现**的行为，未实现的写在"已知边界"里。

## 1. 它解决什么问题

Sound Designer 要做一个声音，第一个问题不是"怎么设计"，而是"这台电脑上到底有什么能用"。

过去这个答案靠猜：翻 Program Files、看插件目录、凭名字推测哪个是压缩器。Platform 1.3 把这件事
变成一次扫描 + 一份机器可读的说明书：

```
发现 → 登记 → 验证 → 对外读取
```

- **发现**：读注册表、扫插件目录、查 PATH、找模型与预设。
- **登记**：统一成一条 `ToolRecord`，有稳定 ID，重装换盘不换身份。
- **验证**：区分"看见文件"和"确认真能用"，等级只升不虚报。
- **读取**：Library / Sound Designer / Audio Bus 通过 5 个协议方法直接拿走。

Platform 只负责说明书。**它不转发工具调用**——调用由各模块按说明书里的入口自己执行。
这是刻意的边界：Platform 不该变成一个什么都代理的中间人。

## 2. 一条记录的完整字段

```jsonc
{
  "toolId": "vst3-8f3a1c...",        // 稳定身份，见 §4
  "name": "FabFilter Pro-Q 3",
  "kind": "Vst3Plugin",              // 10 种，见 §3
  "version": "3.24.0",
  "vendor": "FabFilter",
  "installPath": "C:\\Program Files\\Common Files\\VST3\\FabFilter Pro-Q 3.vst3",
  "executablePath": "...\\Contents\\x86_64-win\\FabFilter Pro-Q 3.vst3",
  "description": "VST3 插件（模块清单可用于参数与类别查询）",
  "locations": [                      // 一个工具可以有多个安装位置
    { "path": "...", "form": "bundle", "exists": true, "source": "vst3:scan-root" }
  ],
  "capabilities": [                   // 能力 ≠ 工具，单独成条，见 §5
    {
      "capabilityId": "process-audio",
      "name": "音频处理",
      "category": "operation",
      "inputs": [{ "name": "buffer", "type": "audio/buffer", "required": true }],
      "outputs": ["audio/buffer"],
      "invocation": "PluginHost",
      "level": "Discovered",          // 关键：没验证过就写 Discovered
      "risk": "Normal",
      "supports": ["处理音频缓冲并输出结果"],
      "doesNotSupport": ["在 Platform 进程内加载", "离线批量渲染（需宿主支持）"],
      "requiresUserConfirmation": false,
      "requiresHumanAction": false,
      "mayIncurCost": false,
      "externalDependencies": ["vst3-host", "realtime-audio-thread"],
      "stability": "Unknown",         // 没实测过就写 Unknown
      "limitation": "未验证：需要宿主提供音频缓冲与实时线程。"
    }
  ],
  "dependencies": ["vst3-host"],
  "compatibility": ["format:vst3", "binary:x86-64"],
  "state": "Active",                  // Active / Missing / Moved / OfflineVolume / NeedsReview
  "level": "Verified",                // 整条记录的最高已确认等级
  "risk": "Normal",                   // 各项能力中的最高风险
  "limitations": ["加载/参数/音频处理三级验证尚未实现…"],
  "tags": ["Fx", "Dynamics"],
  "firstSeenAt": "2026-11-02T10:00:00Z",
  "lastSeenAt":  "2026-12-02T15:45:00Z",
  "lastVerifiedAt": "2026-12-02T15:45:00Z",
  "lastVerificationNote": "插件二进制导出 GetPluginFactory 入口；元数据来自二进制版本资源。",
  "evidence": { "cid": null, "moduleInfoPresent": false, "exportsPluginFactory": true }
}
```

**给人看的部分**：`name` / `description` / `limitations` / `vendor` / `version`。
**给 Agent 用的部分**：`capabilities[].invocation` / `level` / `risk` / `inputs` / `outputs`。

两者在同一份数据里，不让下游去猜。

## 3. 发现的对象类型

| Kind | 发现方式 | 说明 |
|------|----------|------|
| `Application` | 注册表 Uninstall（HKLM x64 / HKLM x86 / HKCU） | 过滤系统组件、补丁、KB 更新、`Update for` |
| `Vst3Plugin` | 标准 VST3 目录 + 注册表 `SOFTWARE\VST3` 自定义路径 | bundle 与裸 DLL 都支持 |
| `Vst2Plugin` | 标准 VST2 目录 + 注册表 `SOFTWARE\VST` | 靠 DLL 内 `VSTPluginMain` 入口判定 |
| `SampleLibrary` | 库描述文件（`.nicnt` / `.nkl` / `.nkc` / `.vslibrary` / `.h2p` / `library.json`） | 只在深度扫描时做 |
| `SampleDirectory` | 有音频内容但没有库描述文件 | 与上一行**不可混用**，见 §11 |
| `Preset` | `.vstpreset` / `.fxp` / `.fxb` / `.ffp` | **按目录登记**，一个文件一条会爆表 |
| `LocalModel` | Ollama manifests / `.gguf` / HuggingFace 缓存 | 只登记文件与大小 |
| `CliTool` | PATH（排除 Windows 目录与批量工具链目录） | 可选执行 `--version` 探测 |
| `Sdk` | .NET SDK 目录 / 全局 npm 包 | 有意不扫 NuGet 全局缓存 |
| `AutomationScript` | 仅 `extraRoots` 指定 | **不主动遍历个人文档** |
| `Unknown` | — | 兜底 |

### 关键区分：发现软件 ≠ 发现能力

装了一个软件，只知道"它在那儿"。它能不能被调用、怎么调、有什么副作用——
这些必须逐项确认，分别写在 `capabilities[]` 里。一份只有名字的清单不是说明书。

## 4. 身份：为什么重装不换 ID

`toolId` 决定"这是不是同一个工具"。优先级从稳到弱：

1. **VST3 的 CID**（`moduleinfo.json` 里的 Class ID）—— 插件自己声明的类标识，与安装路径无关。
2. **MSI ProductCode**（注册表项名是 GUID 时）。
3. **规格化产品名 + 厂商** —— 规格化会去掉末尾版本号与架构后缀（`Ozone 11 (x64)` → `Ozone`）。
4. **规范化路径** —— 最后兜底。

实例：`Studio One 6.1` 升级到 `7.0`，`toolId` 不变，只更新 `version`，扫描结果里算 `Updated` 而不是
"新增一条 + 旧的消失"。

**已知取舍**：中缀版本号不规格化。`iZotope RX 11 Audio Editor` 里的 `11` 不会被去掉——
去掉它虽然能提升跨版本稳定性，但也会把 `RX 11` 和 `RX 12` 并成一条，装了两代时张冠李戴。
这是保守选择，写在 ADR-015 里。

## 5. 验证等级：五级，只升不虚报

| 等级 | 含义 | 达成条件（有证据才算） |
|------|------|------------------------|
| `Discovered` | 已发现 | 文件或注册表项存在 |
| `Identified` | 已识别 | 能读出名称/版本/厂商 |
| `Verified` | 已验证 | **两条独立证据互相印证** |
| `Invocable` | 可调用 | 存在确定的非 GUI 调用入口，且实测可用 |
| `Controllable` | 可完整控制 | 能参数化驱动并确认结果 |

不同对象的"Verified"含义不同，代码里逐条实现：

- **VST3**：`moduleinfo.json` 的厂商/产品名与二进制版本资源一致；或 bundle 结构完整
  **且** 二进制真的导出了 `GetPluginFactory`。
- **软件**：注册表声称装在 X，文件系统在 X 确实找到了可执行文件。
- **VST2**：DLL 内含 `VSTPluginMain` 入口标记（`Identified`，不做加载验证）。
- **CLI**：`--version` 成功返回版本字符串（`Invocable`）；退出码非 0 或超时一律停在 `Identified`。

**`Controllable` 目前对任何真实工具都未达成**。没有原生宿主进程，就没有"完整控制"，
这个等级先空着，而不是拿"能启动"冒充。

### 验证不会自己往上跳

`VerifyTools` 只做复核：位置还在不在、证据还成不成立。等级**只会保持或下降**。
唯一的例外：CLI 在 `allowProcessProbe=true` 时重新探测并成功，才允许升到 `Invocable`——
因为那确实拿到了新证据。

## 6. 风险等级：Agent 调用前必须看

| 等级 | 含义 | 典型例子 |
|------|------|----------|
| `ReadOnly` | 只读查询 | 读安装路径、读预设清单 |
| `Normal` | 普通操作 | 启动程序、加载插件 |
| `Reversible` | 可逆修改 | 应用预设、改设置 |
| `Irreversible` | 不可逆 | **卸载软件**、删除文件 |
| `Network` | 外部网络 | 联网下载/上传 |
| `Costly` | 可能产生费用 | 付费 API、购买 |

记录的 `risk` 取各项能力的**最高**值。装了软件就有卸载能力，所以软件类记录普遍是
`Irreversible`——这是刻意的：Agent 看到 `Irreversible` 就该先问人。

## 7. 状态：消失不等于删除

| 状态 | 含义 |
|------|------|
| `Active` | 最近一次扫描确认存在 |
| `Missing` | 所有已知位置都不存在（卸载/移动/盘未插） |
| `Moved` | 位置变了但身份匹配 |
| `OfflineVolume` | 所在卷离线，不能判卸载 |
| `NeedsReview` | 同名多份或证据冲突，需人工裁决 |

**扫描发现"不见了"只改状态，不删记录**。原因很实际：外接盘没插、软件临时卸载重装，
都会表现为"消失"。删了就再也解释不了"这个工具去哪了"，而且重装后会被当成新工具。

`Missing` 判定只针对**本轮真正扫过的类型**：只扫 VST3 的那一轮，绝不会把 162 个已装软件
全标成 `Missing`。

## 8. 协议接口（10 个方法）

| 方法 | 权限声明 | 用途 |
|------|----------|------|
| `DiscoverTools` | `platform.capability.discover` | 触发一轮扫描，返回账目（新增/更新/未变/消失/错误） |
| `ListTools` | `platform.capability.read` | 按类型/状态/等级/风险/文本查询 |
| `GetTool` | `platform.capability.read` | 取单条完整说明书 |
| `VerifyTools` | `platform.capability.verify` | 复核指定工具（或全部） |
| `GetToolCatalog` | `platform.capability.read` | 拉整份文档（带 `caveats`，说明我们不知道什么） |
| `GetScanHistory` | `platform.capability.read` | 最近几次扫描的账；给 `runId` 时返回该轮的逐条变化 |
| `ListLibraryRoots` | `platform.capability.read` | 已登记的音源库根目录 |
| `AddLibraryRoot` | `platform.capability.configure` | 添加根目录（立即验证可访问） |
| `RemoveLibraryRoot` | `platform.capability.configure` | 移除根目录（不动磁盘内容） |
| `ReportPluginProbe` | `platform.capability.verify` | 由具备宿主能力的产品上报插件探测结果 |

权限拆成三档的理由：读说明书是常规操作；触发全盘扫描要摸磁盘；触发验证可能启动程序。
不能因为应用"注册了"就默认三件事都能做。

### 返回的账目（DiscoverySummary）

```jsonc
{
  "runId": "run-20261202154525-9a062",
  "startedAt": "...", "completedAt": "...",
  "totalFound": 256,
  "added": 256, "updated": 0, "unchanged": 0, "missing": 0,
  "byKind": { "Application": 162, "Vst3Plugin": 65, "CliTool": 24 },
  "errors": ["[cli] note: skipped 551 executable(s) under toolchain directories"],
  "elapsedMilliseconds": 1140
}
```

`errors` 不是"失败了"，而是"这一轮有什么没能看清"。无权限的目录、超时的探测、
被跳过的批量目录，全都在这里如实列出——不吞掉。

## 9. 存储（Schema 5 / 9 张新表）

| 表 | 作用 | 版本 |
|----|------|------|
| `tools` | 主表。可查询列（kind/state/level/risk/name）+ 完整 `document` JSON | v4 |
| `tool_locations` | 一个工具的多个安装位置，`PRIMARY KEY (tool_id, path)` | v4 |
| `tool_capabilities` | 能力清单，`PRIMARY KEY (tool_id, capability_id)` | v4 |
| `tool_verifications` | **追加式**验证历史，不覆盖 | v4 |
| `discovery_runs` | 每轮扫描的账 | v4 |
| `library_roots` | 音源库根目录（用户配置 + 自动探测） | v5 |
| `scan_state` | 增量扫描的作用域签名 | v5 |
| `discovery_changes` | 逐条变化记录（只增） | v5 |
| `plugin_probe_reports` | 外部上报的原始证据（保留每一次） | v5 |

位置与能力是**整体替换**语义，不是增量合并：一次扫描给出的是当前事实的全集，
增量合并会让"插件少了一个能力"这种变化永远显示不出来。

## 10. 音源库：库、素材目录、预设是三回事

扫描音源库**不等于**扫描全部音频文件。Platform 只回答"这台机器上有哪些库、在哪、多大、能不能用"，
里面每条声音的索引是 Library 的事。

| 类型 | 判定 | 含义 | 能否被宿主当库加载 |
|------|------|------|--------------------|
| `SampleLibrary` | 有库描述文件 | 正规安装的库，带厂商与格式 | 可以（需对应采样器） |
| `SampleDirectory` | 有 ≥20 个音频文件，无描述文件 | 素材集合，宿主不认识它 | 不可以，只能当文件夹浏览 |
| `Preset` | `.vstpreset` / `.fxp` / `.fxb` / `.ffp` | 插件预设，按"厂商×产品"聚合 | 不适用 |

**为什么必须分开**：把 `E://音源库//Krotos` 标成"库"，下游会以为宿主能加载它；
实际它只是 1955 个 wav 的集合。分开之后，Sound Designer 一眼能看出"这里有内容，但不能当乐器用"。

### 根目录从哪来

1. **用户添加**（`AddLibraryRoot`）：立即校验目录可访问，加错马上知道。
2. **自动探测**（深度扫描时）：在固定盘根目录找名字含"音源/采样/音色/Sample/Library"等的目录，
   再**看内容**（两层内是否有≥5 个音频文件或库描述文件）才算候选。
   只看名字会把 `SteamLibrary` 当成音源库——实测就这么错过一次，所以加了内容校验。
3. **一次性指定**（`DiscoverTools.extraRoots`）：适合临时排查。

扫描粒度：根目录 → 厂商目录 → 产品目录，最深两层。根目录本身只有在"它就是库"（自带描述文件）时
才单独成条，否则一个装着 30 个库的音源盘会被整盘吞成一条，子库全看不见。

### 记录什么

`installPath`、`evidence.audioFileCount`、`evidence.fileCount`、`evidence.totalBytes`、
`compatibility`（格式）、`version`（能从描述文件读出时）、`state`（可访问性）。

规模统计有双上限（音频 20000 / 文件 60000），触顶时 `truncated=true` 并在 `limitations` 里写明
"数量与容量为下限值"。两个上限分开是必要的：单个上限会让 `.nki` 这类索引文件把音频数挤掉，
实测把 1626 个音频数错成 107。

## 11. 增量扫描

目标：**大部分时候不该重扫**，但要能发现"就地升级"。

### 判定方式：作用域 + 签名

每个"扫描器@根目录"是一个作用域，存一份签名。全部签名不变 → 整个扫描器跳过，直接复用库里记录。

| 扫描器 | 签名 | 深度 |
|--------|------|------|
| 已装软件 | Uninstall 子键数 + 最新写入时间 | 注册表 |
| VST3 | 目录树条目数 + 最新写入时间 | 3 层 |
| VST2 | 同上 | 2 层 |
| 预设 / 音源库 | 同上（条目上限 3000–4000） | 2 层 |
| 本地模型 | 同上 | 3 层 |
| CLI | PATH 字符串哈希 | — |
| SDK | .NET SDK 目录数 + npm 包数 | — |

**为什么不能只看顶层目录**：插件"就地升级"只改 `Contents/x86_64-win/*.vst3`，顶层目录 mtime 不变。
只数顶层会把升级漏掉——那正是最该发现的变化。所以按扫描器特性下探 2–3 层。

**为什么软件要看"最新写入时间"**：只数子键数量，装/卸能发现，但**升级版本数量不变**，会漏。
注册表每个键自带 LastWriteTime，升级必改它。

### 跳过的语义

跳过的扫描器**复用库里记录**并计入 `unchanged`，`skippedScopes` 里列出具体作用域。
不这么做的话，summary 会显示"本轮发现 0 条"，把"没变化"说成"什么都没有"。

跳过的类型**不参与"消失"判定**——否则只扫 VST3 的那一轮会把 162 个软件全标 Missing。

强制全量：`DiscoverTools.incremental = false`（排查"为什么没发现"时用）。

### 实测

| 场景 | 耗时 | 结果 |
|------|------|------|
| 首次深度扫描（279 条） | 3.8–5.5 s | added=279 |
| 第二次深度扫描 | **0.44 s** | skipped 20 个作用域，unchanged=279，updated=0 |

## 12. 扫描历史与变化记录

每轮扫描的账落 `discovery_runs`，每条变化落 `discovery_changes`（只增不覆盖）：

| 变化 | 判定 |
|------|------|
| `Added` | 库里没有这个 ID |
| `Updated` | 版本/厂商/路径/等级/能力数变了 |
| `Moved` | 身份没变、主路径变了（版本不变） |
| `Missing` | 本轮扫过该类型，但所有位置都不在 |
| `Restored` | 此前 Missing，本轮又出现（**不计入 Added**） |

`Detail` 写清"版本 1.0 → 2.0""路径 A → B"，不需要人去 diff 两份 JSON。

位置历史会保留：旧路径不删，标 `exists=false`（最多 8 条），回答"这插件以前装哪了"。

## 13. 插件探测：为什么由 Audio Bus 上报

Platform **不加载插件**，这条边界是硬的：

- 在 Host 进程里 `LoadLibrary` + `GetPluginFactory`，一个坏插件就能把整个 Platform 带走；
- VST3 需要实时音频线程，Platform 不该承载音频引擎。

而 WEN Audio Bus 已经有**隔离子进程**的插件宿主（插件崩了只死子进程）。
所以正确分工是：**谁有能力安全测，谁来测；Platform 只记账**。

### 契约

```jsonc
// ReportPluginProbe（权限：platform.capability.verify）
{
  "toolId": "vst3-8f3a…",     // 优先；没有则用 cid
  "cid": "565354…",
  "load": "Loaded",           // NotAttempted | Loaded | Failed | CrashedHost
  "parametersReadable": true,
  "parametersWritable": false,
  "audioProcessed": true,
  "automationVerified": false,
  "notes": "loaded in isolated child process"
}
```

`reportedBy` **不接受客户端填写**：Host 一律用会话里的应用 ID 覆盖，
否则谁都能冒充 Audio Bus 给别人刷等级。

### 等级怎么抬

**只按实测到的那一级抬，不多抬一格**：

| 上报 | 效果 |
|------|------|
| `load=Loaded` | `host-load` → `Invocable` |
| `parametersReadable=true` | `parameters` → `Invocable` |
| `audioProcessed=true` | `process-audio` → `Invocable` |
| `automationVerified=true` | 上述能力 → `Controllable` |
| `load=CrashedHost` | `host-load` → `Verified`，`doesNotSupport` 记"加载失败"，**不要重试** |

没上报的能力原样不动。加载成功但没测音频 → 音频能力仍是 `Discovered`。

### 现状

本机 69 个插件中**没有任何一个收到过上报**，所以全部停在 `Discovered`。
`GetToolCatalog.caveats` 会明说这一点：是"未知"，不是"不能"。

## 14. 已知边界（如实）

1. **没有原生插件宿主**。VST3/VST2 的"能加载 / 能读参数 / 能处理音频"三级验证由
   Audio Bus 上报（§14）；截至本次，本机 69 个插件无一条上报，全部停在 `Discovered`。
   这不是没做，是这一层不该由 Platform 承担——它需要实时音频线程。
2. **`Controllable` 等级当前无人达成**（`Elevate` 已支持，但没有真实上报触发过）。
3. **预设按目录登记**。单个预设文件不成条，否则说明书会变成上万行文件清单。
4. **音源库只认标准库描述文件**。非标准安装（例如把 Kontakt 库放在 `E:\音源库`）需要
   `extraRoots` 定向扫描，或者等后续做"用户指定库根目录"的配置项。
5. **增量扫描按容器判定**。签名是"条目数 + 最新写入时间"，深度 2–3 层。
   只改文件内容且不改 mtime 的场景（极少）会漏；条目超上限的目录（`truncated`）签名视为不稳定，
   每次都会重扫。
6. **音源库不含"声音清单"**。只登记库的位置与规模，不索引里面的每条声音——那是 Library 的职责。
7. **CLI 扫描会跳过批量工具链目录**（`usr/bin`、`mingw64`、Visual Studio、Windows Kits、
   Android SDK、`node_modules`）。实测本机跳过 551 个 exe——它们是某个 SDK 的内部零件，
   不是可编排的能力。需要时用 `extraRoots` 定向扫。
8. **GUI 程序不做命令行探测**。它可能无视 `--version` 直接弹窗，把用户屏幕当实验场。
9. **GUI 自动化只给弱信号**（控制台子系统、`.tlb` 类型库、App Paths 注册），
   一律 `Discovered`，不冒充"可自动化"。扫描期间绝不启动 GUI 程序。
10. **不读文件内容做插件指纹**（`ComputeSignatures` 默认关闭）。开深度扫描才计算内容签名前缀。
