# 本机能力说明书（Platform 1.3）验收报告

- 日期：2026-12-02
- 环境：Windows 10.0.19045 x64 ／ .NET SDK 10.0.401 ／ 单机
- 结论口径：**测试（夹具/Mock）与真实环境分开汇报**；没有跑过的不写"通过"。

## 0. 总览

| 项 | 结果 |
|----|------|
| 全量测试 | **187 例全部通过**（1.2 基线 156 例 + 本次新增 31 例：Unit 23 / Integration 8） |
| 编译 | 0 错误 0 警告（新增代码） |
| 真实扫描（标准） | 256 条，0.88–1.14 s |
| 真实扫描（深度） | 277 条（含 21 个预设集 / 5517 个预设文件），2.6 s |
| 达到 `Controllable` 的工具 | **0**（如实：没有原生宿主，不冒充） |
| 本机发现的遗留问题 | 6 条注册表残留（已卸载但注册表仍在），已标 `NeedsReview` |

---

## 1. 十项验收测试逐条结果

### 测试一：扫描本机已安装软件 — **通过（真实环境）**

- 读取 HKLM x64（178 个子键）、HKLM x86（366）、HKCU（12），合计 556 条注册表项。
- 过滤系统组件、补丁、KB 更新、`Update for` 后，得到 **162 条真实软件**。
- 抽样核对：`7-Zip` / `Accentize Chameleon` / `Counter-Strike 2` 等名称、版本、厂商与注册表一致。

### 测试二：扫描 VST3 插件 — **通过（真实环境）**

- 扫描 `C:\Program Files\Common Files\VST3`（38 项）、`Program Files (x86)\...\VST3`（1 项）等标准根。
- 得到 **65 个 VST3 插件**，名称/厂商/版本来自 `moduleinfo.json` 或二进制版本资源。
- 抽样：`FabFilter Pro-Q`（FabFilter，2.1.5.40）、`dxRevive`（accentize，1.0.1）、`dearVR PRO 2`（Dear Reality，2.1.0.1）。

### 测试三：扫描插件版本和路径 — **通过（真实环境）**

- 每条插件记录同时给出 `installPath`（bundle）与 `executablePath`（内部二进制），
  以及 `locations[]` 两条位置（`bundle` + `dll`）。
- 版本来源可追溯：`evidence.moduleInfoPresent` 为 `false` 时，版本来自二进制版本资源，
  记录里同时标注"缺少 moduleinfo.json，可靠度较低"。

### 测试四：识别工具的调用方式 — **通过（真实环境）**

- 每个能力都带 `invocation`：插件 = `PluginHost`；CLI = `CommandLine`；预设 = `FileInterface`；
  本地模型（Ollama）= `LocalProtocol`。
- 真实样本：`dotnet` / `git` / `python` / `node` 等 24 个 CLI 工具标注了具体可执行文件路径作为调用入口。

### 测试五：执行能力验证 — **通过（真实环境）**

- 无探测：24 个 CLI 全部停在 `Identified`（不启动任何程序）。
- 允许探测（`--probe`）：**11 个升到 `Invocable`**，均取得真实版本输出：

  | 工具 | 输出 |
  |------|------|
  | bash | GNU bash, version 5.3.15(1)-release |
  | dotnet | 10.0.401 |
  | git | git version 2.56.0.windows.2 |
  | git-lfs | git-lfs/3.8.0 |
  | node | v22.22.2 |
  | python / python3 | Python 3.13.14 |
  | tig | tig version 2.6.1 |
  | wix | 7.0.0+b8977d6 |
  | dotnet-dump | 10.0.750501+ad724c4b… |
  | workbuddy-pdf | workbuddy-pdf 0.1.0 |

- **正确的负向结论**（同样是验证的产出）：
  - 7 个 GUI 程序（`git-gui` / `gitk` / `pythonw` / `QuickTimeUpdateHelper` / …）**跳过探测**，避免误弹窗口；
  - `workbuddy-cua` 3 秒超时 → 判为不可脚本化，停在 `Identified`；
  - `git-receive-pack` / `git-upload-pack` / `scalar` 退出码 129 → 停在 `Identified`。

### 测试六：重新扫描后正确更新变化 — **通过（夹具 + 真实）**

- 夹具：改写 `moduleinfo.json` 版本 `1.0.0 → 2.0.0` 后重扫，`updated=1 / added=0`，版本字段同步更新。
- 真实：对同一机器连续扫描两次 → `added=0 updated=0 unchanged=256`（**幂等**，无误报变更）。

### 测试七：卸载或移动工具后识别状态变化 — **通过（夹具 + 真实副产品）**

- 夹具：删除 `.vst3` 目录后重扫 → `missing=1`，记录状态转 `Missing`，**记录未被删除**，
  能力与位置历史仍可读；`VerifyTools` 返回"所有已知位置均不存在"。
- 真实验证（意外收获）：本机 6 条注册表残留被识别为 `NeedsReview`——
  `Counter-Strike 2`、`Dear Esther: Landmark Edition`、`BOMBANANA! Demo`、
  `Steinberg SKI Component`、`Avid Loopmasters Sample Pack`、`Reformer Pro (64-bit)`。
  这是真发现：软件已卸载，注册表还在，此前无从察觉。

### 测试八：Library 能读取能力说明 — **通过（Integration，真管道）**

- 一个只声明 `platform.capability.read` 的客户端：
  - `GetToolCatalog` 成功拿到结构化说明书（含 `caveats`）；
  - `DiscoverTools` 被拒（`CAPABILITY_DENIED -32003`）——证明"读"与"扫"权限确实分开。

### 测试九：模拟 Sound Designer 读取能力说明 — **通过（Integration，真管道）**

- 以 `ApplicationKind.Daw` 注册的客户端的典型查询：
  `GetToolCatalog({kinds:[Vst3Plugin], maxRisk:Normal})` → 直接得到插件列表，
  每项带 `process-audio` 能力、`Invocation=PluginHost`、`Level=Discovered`、`Limitation` 明示"未验证"。
- 结论：Sound Designer 不需要自己研究电脑里装了什么，也不需要猜"这个插件能不能自动调"——
  说明书直接说"不能，因为没验证"。

### 测试十：从干净环境重新部署并验证核心功能 — **通过**

| 步骤 | 结果 |
|------|------|
| `dotnet clean` + 全量重建 | 成功，13.4 s，新增代码 0 警告 |
| 全新数据目录（无 platform.db） | 迁移 1→2→3→4 自动应用，`user_version=4`，18 张表 |
| 首次扫描 | 256 条，`added=256` |
| 二次扫描 | `added=0 updated=0 unchanged=256` |
| 导出 JSON 说明书 | 成功，含 256 条工具与 `caveats` |

---

## 2. 真实环境实测数据

```
kind              数量    说明
Application        162    556 条注册表项过滤后
Vst3Plugin          65    含 20 个达到 Verified（导出 GetPluginFactory）
Vst2Plugin           4    其中 1 个 x86 已标注架构不兼容
CliTool             24    跳过 551 个工具链 exe
Preset              21    深度扫描；5517 个预设文件（.ffp 为主）
SampleLibrary        0    本机无标准库描述文件（如实为空）
LocalModel           0    本机无 ollama/gguf/HF 缓存（如实为空）
Sdk                  1    .NET SDK 10.0.401

verification level  数量
Identified          215
Verified             40
Invocable             1
Controllable          0

state               数量
Active              250
NeedsReview           6
```

数据库规模：`tools` 256 行、`tool_locations` 300 行、`tool_capabilities` 672 行。

---

## 3. 测试与真实环境的边界（避免"看起来通过"）

| 结论 | 依据 | 性质 |
|------|------|------|
| 协议 5 方法可用、权限分档生效 | Integration 8 例，真 Host + 真管道 + 真 SQLite | 真实 |
| 身份稳定（跨盘、跨版本） | Unit 6 例 | 真实（真实文件系统夹具） |
| VST3 解析（moduleinfo / 导出表） | Unit 4 例 + 本机 65 个真实插件 | 真实 |
| VST2 入口判定 | Unit 1 例 + 本机 4 个真实插件 | 真实 |
| 删除后标 Missing | Integration 1 例（夹具目录） | 真实文件系统，非本机软件 |
| 卸载真实软件后状态变化 | **未做**（不能在用户机器上卸软件） | 用夹具替代，已说明 |
| 插件能否加载/处理音频 | **未实现**，全部标 `Discovered` | 明确未做 |

---

## 4. 本轮发现并修掉的问题（开发过程中）

| # | 问题 | 表现 | 处理 |
|---|------|------|------|
| 1 | 注册表值读取器缓冲区长度错 | 键能打开、值全读成 null → 已装软件 0 条 | 第二次 `RegEnumValue` 前重置名称缓冲区长度（否则无空字符位置，返回 234） |
| 2 | 扫描器状态被上层覆盖 | 残留项被标 `Active`，与"文件全不在"的事实矛盾 | 目录层不再强行 `State=Active`，尊重扫描器的 `NeedsReview` |
| 3 | CLI 名字用 FileDescription | Git 的 9 个 exe 显示成 9 行同名 "Git for Windows" | 改用文件名（即用户实际敲的命令），描述另存 `description` |
| 4 | CLI 清单被工具链淹没 | 325 条，其中 300 条是 `cat`/`awk`/`base64` | 跳过 `usr/bin`、`mingw64`、VS、Windows Kits、Android SDK、`node_modules`；跳过数如实上报（551） |
| 5 | 预设按文件登记 | 单机 5517 条，说明书变文件清单 | 改为按"厂商×产品"聚合 → 21 条 |
| 6 | GUI 程序被 `--version` 探测 | 可能直接弹窗 | 读 PE Subsystem，非控制台程序一律不探测 |
| 7 | 控制台中文乱码 | 重定向输出后破折号变乱码 | 工具入口统一 `Console.OutputEncoding = UTF8` |

---

## 5. 仍然存在的限制

1. **插件加载级验证未实现**：VST3/VST2 的"能加载 / 能读参数 / 能处理音频"三级全部停在 `Discovered`。
   这一层需要原生宿主与实时音频线程，属 Audio Bus / 宿主组件职责，不应由 Platform 承担。
2. **`Controllable` 无样本**：不拿"能启动"冒充"能完整控制"。
3. **无增量扫描**：每轮全量，靠主键覆盖；插件上千后需按目录 mtime 跳过。
4. **音源库发现率低**：只认 `.nicnt`/`.nkl`/`.nkc`，非标准安装（如 `E:\音源库`）需 `extraRoots`。
5. **中缀版本号不规格化**：`RX 11 Audio Editor` 保留 `11`，跨大版本升级表现为"新增 + 消失"。
6. **CLI 探测需要显式开启**，默认不执行任何程序（安全默认）。

## 6. 下一步建议

1. 让 Sound Designer 侧接入 `GetToolCatalog`，用真实需求反向校准说明书字段（现在字段是按分析设计的）。
2. 插件"能加载"这一级交给 Audio Bus：它已经有实时音频线程，可由它上报加载结果，
   Platform 只负责把结论写进 `capabilities[].level`（事件驱动，不必 Platform 自己跑音频）。
3. 给音源库加持久化的"库根目录"配置，替代每次传 `extraRoots`。
4. 插件数量上千前，补增量扫描（目录 mtime + 单插件 mtime）。
