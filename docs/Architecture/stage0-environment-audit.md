# Stage 0：项目环境审计报告

**审计时间：** 2026-10-12
**审计方式：** 全部为实际检查结果；只读审计；未修改任何现有项目文件。
**审计人：** Step5 (Preview)

---

## 1. 当前工作目录

- 工作区：`E:/WorkBuddy Ai/2026-10-12-21-01-52/`（初始为空目录）
- 新建 Platform 项目目录：`E:/WorkBuddy Ai/2026-10-12-21-01-52/WEN-Audio-Platform/`

## 2. .NET 环境（已实测）

| 项目 | 实测结果 |
|---|---|
| dotnet 可执行文件 | `C:\Program Files\dotnet\dotnet.exe`（**不在 PATH**，须用全路径调用） |
| SDK 版本 | **10.0.401**（.NET 10 LTS） |
| NuGet 源 | nuget.org（SoundCleaner 的 `NuGet.config` 已验证 `<clear/>` + nuget.org 单源，Platform 采用同样配置） |
| 临时目录 | 本机跑 `dotnet` 前需 `export TEMP='E:\Temp'`（来自 SoundCleaner 项目约定，已采纳） |

**结论：Platform 目标框架 `net10.0`，采用 .NET 10 + C#，与 Cleaner 技术栈一致，可直接复用其工程约定。**

## 3. 现有 Cleaner 项目审计（只读，已实际读取）

**路径：** `E:\WorkBuddy Ai\SoundCleaner\`

### 3.1 工程结构（实际列出）

```
WENSoundCleaner.slnx
├── src/WENSoundCleaner.App/     WPF 外壳（单实例、托盘、各类窗口）
├── src/WENSoundCleaner.Core/    产品核心（无 UI 依赖）
├── tests/WENSoundCleaner.Tests/ Core 测试（基线 680 条）
├── tests/WENSoundCleaner.UiTests/ UI 测试（基线 204 条）
└── tools/WENSoundCleaner.Benchmarks/ 30 万行规模验证（手动）
```

Core 主要模块（实际源码清单）：`Scanner`、`Hashing`(SHA-256)、`Files`(FileMoveService 移动/FileMoveWorkflow)、`Cleanup`(清理+回收站)、`Restore`(回收站解析恢复)、`Merge`(合并)、`Packages`(音效包)、`Directories`(空文件夹)、`Jobs`(OperationGate/检查点/断点恢复)、`Query`、`Metadata`(AudioMetadataReader)、`Database`(DatabaseService/DatabaseSchema/SqliteTime)、`Libraries`、`FolderDiff`、`Models`、`Workflows`。

**Cleaner 已是一名"审计充分、测试充分、有历史纪律"的成熟项目，Platform 不得干扰其开发。**

### 3.2 真实数据库结构（只读连接实测，`mode=ro`）

数据库文件：`E:\WEN Sound Cleaner Data\Database\wensoundcleaner.db`
文件大小：372,097,024 B；`user_version=2`；`journal_mode=delete`

**3 张用户表 + 7 个索引（与项目记忆中的基线完全一致）：**

| 表 | 行数（实测） | 关键列 |
|---|---|---|
| `Libraries` | 5 | Id INTEGER PK AUTOINCREMENT；Name；RootPath（NOCASE 唯一索引）；CreatedTime/UpdatedTime |
| `Files` | 537,953 | Id INTEGER PK AUTOINCREMENT；LibraryId FK→Libraries；**FullPath**（与 LibraryId 联合唯一索引，COLLATE NOCASE）；Filename；Extension；FileSize；ModifiedTime；Duration；SampleRate；BitDepth；Channels；Format；**FileHash**（SHA-256，可空，索引）；Status（CHECK IN 'ACTIVE','MISSING','UNREADABLE','DELETED'）；CreatedTime/UpdatedTime；Bitrate |
| `Operations` | 142 | Id；BatchId；OperationType；OperatedTime；OriginalPath；TargetPath；FileStatus；FileSize；Note；FileCount |

**关键结论（对身份体系的影响）：**

1. **Cleaner 现有身份 = `(LibraryId, FullPath)` 联合唯一 + `Files.Id` 自增主键。没有 UUID，没有全局 Asset ID。**
2. `Files.Id` 是表内自增整数，移动库/换机会话时可能变化，且不存在文件系统层面，**不能直接当作 Platform Asset ID**。
3. `FileHash`（SHA-256）天然就是 Platform 的 **Content ID 候选来源**，但注意：增量扫描会先清空 FileHash 再回填，存在"哈希未计算"状态（可空）——与 Platform Content Identity 的 `HashStatus` 概念吻合。
4. **没有任何表存用户标签/收藏/描述**——这些是 Library 的职责，字段所有权划分得到数据印证。
5. 时间列格式为 TEXT `yyyy-MM-dd HH:mm:ss.fff`（毫秒截断约定）。
6. `Operations` 表是物理操作历史（BatchId 分批）——Platform 的 Operation/Event 机制必须与它**并行记录、互不干扰**，而不是替换它。

### 3.3 其他环境事实（来自项目记忆文件，未逐一重新实测，标注来源）

- 真实库数据目录：`E:\WEN Sound Cleaner Data\`（Database/Logs/Cache/Backup 四级分离）。**Platform 测试严禁写入该目录。**
- 本机内存硬件不稳（历史蓝屏诊断），**内存问题处理前不跑大规模磁盘 IO 测试**；期间测试通过/失败次数不作为强证据。→ Platform 压测规模将改为**中量级可复现基准**（万级而非三十万行级磁盘扫描），并如实记录。
- 本机回收站行为特殊（`rm -rf`/SQLite journal 都会进回收站）。→ Platform 测试产物清理将只使用 `FileOptions.DeleteOnClose` / P/Invoke `FILE_FLAG_DELETE_ON_CLOSE` 手法，**不碰用户回收站**。

## 4. 是否已有 Platform 项目

- 工作区内无任何 Platform 代码或文档。**Stage 1 起从零建设。**

## 5. 需要后续提供的材料清单（不阻塞，如实列出）

以下为**无法从本机获得**、但会影响部分文档精度的信息，已在相应文档中标记 TODO，不编造：

1. **WEN Sound Library 的现状**：是否已存在代码库/数据表/用户量。影响：Library 接入规范的"从零建设"措辞（目前按"从零基于 Platform 开发"编写，符合宪法）。
2. **Cleaner 的发布渠道与安装路径**：影响施工单中"服务发现"的具体约定（已按命名管道名固定 + 可配置处理，不依赖安装路径）。
3. **Cleaner 真实用户的音效库目录结构与规模分层**：影响压测基线（已用 537,953 行实测行数作为参考量级）。

## 6. Stage 0 结论

- 环境齐备：.NET 10.0.401 可用，NuGet 可达，目录已建。
- Cleaner 可只读审计，**已获得真实 schema**，施工单具备事实基础。
- 无阻塞项，进入 Stage 1 架构研究。
