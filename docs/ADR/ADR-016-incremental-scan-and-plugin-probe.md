# ADR-016：增量扫描与插件探测协作

- 状态：已采纳（实现于 1.4）
- 日期：2026-12-03
- 关联：ADR-015（本机能力说明书）、ADR-009（单 Host 进程模型）

## 背景

1.3 的扫描是"每轮全量"。实测三种压力：

1. **慢**：本机 279 条要 3.8–5.5 秒，其中大半是重复读取没变过的东西。
2. **噪音**：每轮都全量写库，看不出"这次到底变了什么"。
3. **插件验证缺口**：VST3 的"能加载/能读参数/能处理音频"一直没有结论，全部停在 `Discovered`。

第 3 点不能靠 Platform 自己做：在 Host 进程里 `LoadLibrary` + `GetPluginFactory`，
一个坏插件就能把整个平台带走；而 Audio Bus 的实测数据显示 67 个 VST3 里有 12 个会弄崩宿主进程
（`Core/Plugins/Bridge/PluginBridgeProtocol.cs` 的注释里写着这件事），这也正是它有隔离子进程的原因。

## 决策

### 1. 增量：作用域签名，而不是"全有或全无"

每个"扫描器@根目录"是一个作用域，存一份签名；**所有**签名不变才跳过该扫描器。
半个目录变了就整块重扫——分区重扫会让"哪些该标 Missing"变得难以推理。

**签名的关键取舍：必须下探 2–3 层，不能只看顶层。**

插件就地升级只改 `Contents/x86_64-win/*.vst3`，顶层目录 mtime 不变。
我们最初就是按顶层做的，集成测试立刻暴露：改 `moduleinfo.json` 版本后重扫，`updated=0`。
这条测试（`Test06_Rescan_Detects_Changed_Version`）直接钉住了这个错误。

**软件类必须看"最新写入时间"而不是"子键数量"。**

只数 Uninstall 子键：装/卸能发现，**升级版本数量不变 → 漏**。
注册表每个键自带 LastWriteTime，升级必改它，所以签名 = 子键数 + 最新写入时间。

### 2. 跳过的扫描器要复用记录

跳过 ≠ 没发现。若跳过后 `found` 为空，summary 会显示"本轮发现 0 条"，
把"没变化"说成"什么都没有"，还会让 `byKind` 统计归零。所以跳过的类型直接从库里读回记录塞进结果，
计入 `unchanged`，并在 `skippedScopes` 里列出具体作用域。

跳过的类型**不参与 Missing 判定**——否则只扫 VST3 的那一轮会把 162 个软件全标成消失。

### 3. 变化记录单独存，且"重新出现"不算新增

`discovery_changes` 只增不覆盖，五类：Added / Updated / Moved / Restored / Missing。

- `Moved` 与 `Updated` 分开：身份没变、主路径变了、版本没变 → Moved。
  混合在一起会让下游误以为"版本升级了"。
- `Restored` 单独计数：从 Missing 回来不是"新装的"。原先记进 `Added`，
  会让"磁盘插回来"看起来像"装了新软件"。

### 4. 插件探测：外部上报，Platform 只记账

新增 `ReportPluginProbe`，由具备安全宿主能力的产品调用（目前是 Audio Bus）。

**为什么不是 Platform 自己测**：见背景。这条边界和 ADR-015 的"说明书 ≠ 执行器"是同一条：
Platform 说明白"谁能测、测出了什么"，不亲自下场跑音频。

**身份不信任客户端**：`reportedBy` 由 Host 从会话注入，DTO 里根本没有这个字段。
否则任何注册过的应用都能冒充 Audio Bus 给别人刷等级。

**等级只按实测到的那一级抬**：

| 上报 | 效果 |
|------|------|
| `load=Loaded` | 仅 `host-load` → `Invocable` |
| `parametersReadable=true` | 仅 `parameters` → `Invocable` |
| `audioProcessed=true` | 仅 `process-audio` → `Invocable` |
| `automationVerified=true` | 上述 → `Controllable` |
| `load=CrashedHost` | `host-load` → `Verified` + `doesNotSupport` 记"加载失败" |

没报的能力原样不动。"加载成功"不等于"能处理音频"，不能因为宿主说了一句 Loaded 就把整条记录抬到顶。

### 5. 音源库：库与素材目录必须分开

`SampleLibrary`（有库描述文件，宿主能加载）与 `SampleDirectory`（有内容、无描述文件）是两个类型。
合并会让下游以为 `E:\音源库\Krotos` 能被 Kontakt 加载，实际它只是 1955 个 wav。

自动探测必须**校验内容**，不能只看名字：`SteamLibrary` 也叫 library。
实测第一版就把两个 SteamLibrary 当成了音源库。

## 后果

**好处**

- 增量 8.7×：279 条从 3.8–5.5 s 降到 0.44 s，且不再每轮写库造成假变更。
- 升级、移动、卸载、恢复都能被区分出来，并留有明细。
- 插件验证有了正当通道，且不会因为"谁都能上报"而失控。

**代价**

- 增量按容器判定：只改内容且不改 mtime 的场景（极少）会漏。
- 签名要下探 2–3 层，超大目录用条目上限兜底，触顶即视为"不稳定"，每轮重扫。
- 插件等级目前仍全是 `Discovered`——通道建好了，但 Audio Bus 侧还没接。
  这是"未完成"，不是"已完成"，不许在汇报里模糊掉。

## 备选方案与为何不选

| 方案 | 不选的理由 |
|------|------------|
| 不做增量，只优化解析 | 3.8 s 里主要是重复 IO，优化解析治不了本 |
| 用文件系统 USN Journal 监听变更 | 需要管理员权限、且要常驻服务；与"单 Host 按需退出"模型冲突 |
| Platform 自带插件宿主 | 崩溃隔离做不到（Audio Bus 已经证明 18% 插件会崩宿主），且 Platform 会变成音频引擎 |
| 让客户端自报 `reportedBy` | 任何人可冒充 Audio Bus 刷等级 |
| `load=Loaded` 就把整条记录抬到 `Invocable` | "能加载"不等于"能处理音频"，属于虚报 |
