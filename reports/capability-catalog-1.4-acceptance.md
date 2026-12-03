# Platform 1.4 验收报告：能力发现、验证与跨模块可用性

- 日期：2026-12-03
- 环境：Windows 10.0.19045 x64 ／ .NET SDK 10.0.401 ／ 单机
- 基线：Platform 1.3（HEAD `039a431`，187 例测试）
- 本版：Platform 1.4 ／ 协议 1.4 ／ Schema 5 ／ **208 例测试全通过**

口径：**Socket/夹具（Mock）与真实机器分开汇报**。没有跑过的一律写"未做"，不写成"通过"。

---

## 1. 新增了哪些实际能力

| 能力 | 说明 |
|------|------|
| 增量扫描 | 作用域签名（条目数 + 最新写入时间，深度 2–3 层）；没变就整块跳过并复用记录 |
| 扫描变化记录 | Added / Updated / **Moved** / **Restored** / Missing 五类分开，带"版本 1.0 → 2.0"这类明细 |
| 位置历史 | 工具搬家后旧路径保留（`exists=false`），回答"以前装哪了" |
| 音源库根目录管理 | `Add/List/RemoveLibraryRoot`，加的时候立刻校验可访问；只删配置不动磁盘 |
| 音源库自动探测 | 固定盘根目录按名字找候选，**再看内容**（两层内 ≥5 个音频或描述文件） |
| 库 / 素材目录分类 | 新类型 `SampleDirectory`：有内容但无库描述文件，宿主不认识它 |
| CLI 双探测 | `--version` + `--help`，产出 `VersionText` / `HelpSummary` / `AutomationStability` |
| GUI 自动化弱信号 | 控制台子系统 / `.tlb` 类型库 / App Paths 注册；只给信号，不启动程序 |
| 插件探测上报 | `ReportPluginProbe`：由有隔离宿主的组件上报，Platform 只记账并抬等级 |
| 结构化能力说明 | 每个能力新增 `supports` / `doesNotSupport` / `requiresUserConfirmation` / `requiresHumanAction` / `mayIncurCost` / `externalDependencies` / `stability` |

## 2. 原有能力得到加强

| 原有 | 加强点 |
|------|--------|
| 扫描速度 | 279 条深度扫描 4.9 s → **0.46 s**（增量） |
| 变更判定 | 原来只有 added/updated/missing；现在分出 moved/restored，并给明细 |
| 等级判定 | 插件等级可以由真实宿主结论提升（此前永远停在识别级） |
| 音源库 | 从"只认 `.nicnt`"扩到 6 种描述文件，并区分库与素材目录 |
| CLI | 从"跑一次 `--version`"扩到版本 + 帮助 + 稳定性三件事 |
| 能力说明 | 从"一段描述 + 一句限制"扩到 7 个结构化字段，Agent 可直接匹配任务 |
| 错误处理 | 音源库/探测新增 3 个专用错误码，不再一律 `INVALID_PARAMS` |

## 3. 当前有多少工具

本机实测（`E:\Temp\wen-final`，Schema 5）：

```
发现 279 条
  162  Application
   65  Vst3Plugin
   24  CliTool
   21  Preset（预设集）
    4  Vst2Plugin
    2  SampleDirectory
    1  Sdk

验证等级
  217  Identified
   61  Verified
    1  Invocable
    0  Controllable

状态
  273  Active
    6  NeedsReview（注册表残留，已卸载但注册表还在）
```

- **可调用（Invocable）1 条**：`dotnet` SDK。插件没有一条达到——见 §7。
- **可控制（Controllable）0 条**：不拿"能启动"冒充"能完整控制"。
- 数据库：`tool_capabilities` 773 行、`tool_locations` 323 行、2 次扫描、279 条变化记录。

## 4. 音源库发现情况

### 真实机器

| 步骤 | 结果 |
|------|------|
| 自动探测候选 | 4 个：`E:\音源库`、2 个 `SteamLibrary`、`E:\WEN Sound Library Project` |
| 加内容校验后 | **只剩 `E:\音源库`**（SteamLibrary 里是游戏，不是音频） |
| 登记根目录 | `E:\音源库`（用户添加，label=主音源库） |
| 扫描结果 | 2 条 `SampleDirectory` |

| 目录 | 音频文件 | 总文件 | 容量 | 分类 |
|------|----------|--------|------|------|
| `E:\音源库\Krotos` | 1955 | 4514 | 4.6 GB | SampleDirectory |
| `E:\音源库\Waves` | 1626 | 46488 | 269 MB | SampleDirectory |

**为什么是"素材目录"而不是"库"**：这两个目录里没有任何库描述文件
（`.nicnt` / `.nkl` / `.nkc` / `.vslibrary` / `.h2p` / `library.json`）。
宿主不会把它们识别为可加载的库，只能当文件夹浏览。把它们标成 `SampleLibrary` 是撒谎。

`iZotope`（4 个音频）、`Avid`（0 个）低于"素材目录"阈值（20），未登记——散落素材不构成库。

### 夹具（Mock）验证

| 场景 | 结果 |
|------|------|
| 带 `.nicnt` 的目录 | `SampleLibrary`，厂商 Native Instruments，有 `host-load` 能力 |
| 无描述文件但 40 个音频 | `SampleDirectory`，无 `host-load` 能力，`doesNotSupport` 写明"宿主不会识别为库" |
| 只有 3 个音频 | 不登记（避免噪音） |
| 两个根目录各有同名库 | 合并为一条，两个位置 |
| 多根目录扫描 | 2 个根 → 各自的子库都被发现 |

## 5. 增量扫描情况

| 场景 | 耗时 | 结果 |
|------|------|------|
| 首次深度扫描（279 条） | 2.9–4.9 s | added=279 |
| 第二次深度扫描 | **0.44–0.46 s** | skipped 20 个作用域，unchanged=279，**updated=0** |
| 加速比 | **6.5–10.6×** | 取决于磁盘缓存 |

口径说明：连续三次冷启动实测全量 3029 / 2917 / 2923 ms，增量 444 / 435 / 453 ms。
紧接完整测试套件之后跑第一次全量曾出现 18.9 s——那是磁盘争用与冷页缓存，
不代表常态。上表给的是常态区间，不取最好看的那个数。

跳过的作用域示例：`pc-software@uninstall`、`vst3@c:\program files\common files\vst3`、
`vst2@c:\program files\vstplugins`、`preset@...`、`library@e:\音源库`。

### 一个必须修掉的缺陷（测试抓到的）

第一版签名只看**顶层目录**。集成测试"改 `moduleinfo.json` 版本后重扫"立刻失败：
`updated=0`——因为就地升级只改 `Contents/x86_64-win/*.vst3`，顶层目录 mtime 不变。

这正是最需要发现的变化。改为按扫描器特性下探 2–3 层（`ScanSignature.ForTree`），并给软件类
加上"注册表最新写入时间"（只数子键数量会漏掉版本升级）。

## 6. 跨模块读取测试

全部走真 Host + 真命名管道 + 真 SQLite + 真 SDK（`tests/Integration/ToolCatalogV14IntegrationTests.cs`，7 例）。

| 验收项 | 做法 | 结果 |
|--------|------|------|
| Library 读取能力目录 | `Kind=SoundLibrary`，只声明 `capability.read` | 拿到整份 catalog；尝试扫描被拒（`CAPABILITY_DENIED`） |
| Audio Bus 读取插件能力 | `Kind=AudioBus`，声明 `audio.device.read` + `capability.read` | 拿到插件 `host-load` 能力、`PluginHost` 调用方式、"Platform 不加载插件"的明确说明 |
| Sound Designer 模拟查询 | `Kind=Daw`，按 `process-audio` 能力筛选 | 找到插件，且能看出 `Level=Discovered`、有限制说明——**不是空白的"能用"** |
| 按能力筛工具 | 以 `capabilities[].capabilityId` 过滤，不靠名字猜 | 通过 |
| 识别不可用/验证不足 | 断言 `Level=Discovered` + `Limitation` 非空 + `caveats` 有插件提示 | 通过 |
| 更新后获取最新信息 | 一个客户端扫描 → 另一个客户端立即读到新版本（无需重启） | 通过，`ToolId` 不变 |
| 扫描历史 | `GetScanHistory` 返回 runs；`runId` 返回逐条 changes | 通过 |
| 探测上报 | 模拟 Audio Bus 上报 `Loaded + params + audio` → 等级提升，另一模块立即可见 | 通过 |

### 身份不可冒充（安全）

上报请求里**没有** `reportedBy` 字段，Host 一律用会话的应用 ID 覆盖。
测试里客户端故意传 `reportedBy="spoofed-identity"`，最终记录里是会话 ID，`spoofed` 不出现。

### 等级只按实测抬

上报 `load=Loaded, parametersReadable=true, audioProcessed=null` 时：

- `host-load` → `Invocable`
- `parameters` → `Invocable`
- `process-audio` → **仍是 `Discovered`**（没测就不动）

这条是"不虚报"的核心断言。

## 7. 尚未解决的问题

1. **插件三级验证仍未落地**。契约、记账、抬等级都通了，但 **Audio Bus 侧没有接**，
   本机 69 个插件上报数为 0，全部停在 `Discovered`。
   这是跨仓库改动，本轮边界内没有动 Audio Bus 代码——需要下一轮与 Audio Bus 一起做。
2. **`Controllable` 无真实样本**。逻辑已实现（`automationVerified=true` 触发），但没人上报过。
3. **音源库版本号读不全**。`.nicnt` 是私有二进制格式，只能正则试探，读不到就留 `null`。
4. **增量按容器判定**。只改文件内容且不改 mtime 的场景（极少）会漏；签名触顶的目录每轮重扫。
5. **GUI 自动化只有弱信号**。扫描期间不启动 GUI 程序，所以只能给"可能有 COM/命令行入口"，
   不能给结论。
6. **音源库不含声音索引**。只登记库位置与规模，里面每条声音归 Library 管。

## 8. Mock 与真实的分界（避免"看起来通过"）

| 结论 | 依据 | 性质 |
|------|------|------|
| 增量跳过与复用 | 本机 279 条实测 + Unit/Integration | **真实** |
| 库/素材目录分类 | 本机 `E:\音源库` 实测 + 夹具 | **真实** |
| 版本变化 / 移动 / 卸载 / 恢复 | 假扫描器六轮状态机 + 夹具目录删除 | 真实文件系统，**非真实卸载软件** |
| 插件探测上报 | 模拟 Audio Bus 客户端走真实协议 | **模拟上报方**，非 Audio Bus 真实调用 |
| 插件能否真的加载 | — | **未验证**（这正是缺口） |
| CLI 可调用 | 本机 11 个工具真实 `--version` 输出 | **真实** |

## 9. 测试清单

| 项目 | 数量 | 说明 |
|------|------|------|
| Unit | 120 | 含新增 14：音源库分类 4、签名 2、差异 1、探测 3、根目录 3、线上契约 1 |
| Integration | 45 | 含新增 7：历史 1、根目录权限 1、探测 2、Audio Bus 1、Designer 1、刷新 1 |
| Contract / Migration / Security / Concurrency / Recovery / Compatibility / Performance | 43 | 版本断言与迁移链更新到 v6 校验点 |
| **合计** | **208** | 全部通过 |

## 10. 收尾清理

### 删除的临时产物

| 内容 | 数量/体积 | 来源 |
|------|-----------|------|
| `E://Temp//wen-*` 扫描与测试数据目录 | 573 个 / 约 615 MB（含 platform.db、夹具 .vst3、JSON 导出） | 本轮与上轮验收、集成测试、xunit 临时目录 |
| `E://Temp//{cat,probe,cat-deep}.json`、`wen-commit-1.txt` | 4 个文件 | 扫描导出与提交信息草稿 |

清理后 `E://Temp` 从 5875 MB 降到 5520 MB（去重口径，实际回收约 355 MB）。

### 顺手修掉的根因（否则每次跑测试都会再堆 32 个）

多数测试的 `Dispose` 里 `Directory.Delete` 一直失败，异常被 `catch {}` 吞掉：
SQLite 连接池还持有 `.db` 句柄。修法是删除前先 `ClearAllPools()`，
并给原本完全没有清理逻辑的 `RecoveryTests` / `CompatibilityTests` 补上 `Dispose`。

实测：整轮 208 例测试的残留从 **32 个降到 3 个**。剩下 3 个是
性能测试的输出目录（有意保留的报告）与 2 个 SQLite WAL 句柄时序冲突，已列为已知项。

### 保留的

| 内容 | 理由 |
|------|------|
| `E://Temp//wenbusverify*`、`wensl-audio-tests-*`（331 个） | **不是本轮产物**，属 Audio Bus / Sound Library，不动 |
| `E://项目//platform//**//bin`、`obj`（423 MB） | 当前可运行构建，`.gitignore` 已排除，一条命令可重建 |
| `reports/*.md`、`docs/*` | 正式报告与规范 |
| `E://WEN//WENAudioBus//platform` | 另一个仓库里的游离副本，**只读未动**（上轮已说明） |

### 验收

- Git 工作区：干净（`git status` 无输出）。
- 清理后重建：`dotnet build` 成功；208 例测试全通过；`CatalogInspector diag` 正常。
- 未删除任何用户数据、正式数据库、素材、工程文件或未提交代码。

## 11. 下一步建议

1. **与 Audio Bus 对接探测上报**（最高价值）：Audio Bus 已有隔离子进程宿主，
   在它加载插件后调 `ReportPluginProbe` 即可。预计一次对账就能让几十个插件从
   `Discovered` 升到 `Invocable`，插件才真正"可用"。
2. Sound Designer 接 `GetToolCatalog` + `GetScanHistory`，用真实需求校准字段。
3. 音源库加"库根目录持久化配置界面"与 `.nicnt` 版本解析（若格式可读）。
4. 插件上千后，把增量粒度从"作用域"下沉到"单插件 (mtime,size)"。
