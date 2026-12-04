# WEN Sound Cleaner 接入 WEN Audio Platform 施工单（历史基线 1.0；现状见文首）

> 对象项目：`E:\WorkBuddy Ai\SoundCleaner\`（.NET 10.0.401 + WPF，Core 基线 680 单测 + 204 UI 测试）
> 施工方：DeepSeek ｜ 依据：宪法、《数据模型规范》《事件协议规范》《任务交接协议规范》、Stage 0 只读实测
> 原则：**不推倒重写**（宪法 3）；只做增量接入；现有 3 表 7 索引语义不变；Platform 测试不得写入真实库。

---

## 现状对照（2026-12-04，以代码为准）

本单写于接入之前，其中**四处已被实现推翻**。照正文施工前必须先读这一节：

1. **对象路径失效**：正文写 `E://WorkBuddy Ai\SoundCleaner\`，实际仓库在
   `E://项目//WEN Sound Cleaner\src`（内层还有一层 `src/`）。
2. **`FileAssetMap` 实际是两列**，不是 §1.1 写的一列：
   `asset_id`（Cleaner 侧稳定身份，UUIDv7）与 `platform_asset_id`（Platform 返回的资产 ID，
   未在 Platform 建资产时为 NULL，这是**正常状态**）。
3. **迁移版本是 v3，不是 v2**；且**已去掉外键与 `ON DELETE CASCADE`**（§1.1 的 DDL 和 §3 的迁移脚本均已过期）。
   理由：删库时 `Files` 会随 `Libraries` 级联删除，映射若跟着消失，重新添加同一目录会生成新
   `asset_id`，Platform 侧看到"旧资产消失 + 新资产出现"。留下的孤儿映射是**有意保留**的
   （`file_id` 自增不复用，不会串到别的文件）。
4. **接入已完成且默认关闭**：生产链路（`PlatformGateway` / `FileAssetMapStore` / 任务循环）已装配，
   `PlatformIntegrationOptions.Enabled` 默认 `false`，属灰度开关，不是未完成。
5. **哈希不要等 `AssetHashUpdated`**：Platform 从不产生该事件（它连写回哈希的 API 都没有）。
   Cleaner 侧应把哈希结果随 `CreateAssetVersion` 送出，或由消费方从 `AssetVersionCreated` 取。
6. **测试基线**：现在是 Core 821 + UI 238，不是正文写的 680 + 204。

完整基线见 `handoff/README.md`。


---

## 0. 施工总则（先读）

1. **Cleaner 是"被接入方"，不是"被改造方"**。除本单列明的接入点外，不得改动 Cleaner 现有行为。
2. 所有新增代码放 `src/WENSoundCleaner.Core/Platform/`（建议新目录），UI 接入点隔离在 App 层。
3. **接不接入不影响 Cleaner 单机运行**：Platform 连接失败时全部接入功能静默降级（宪法：产品独立性）。
4. 只增列/增表/增索引；**禁止修改** `Files`/`Libraries`/`Operations` 现有列语义（Stage 0 实测：537,953 行真实数据）。
5. 每个施工项配验收命令，**全部可复跑**；未过验收不算完成。

## 1. 身份映射方案（宪法 4.1：身份不可丢失）

**实测事实**：Cleaner 身份 = `(LibraryId, FullPath)` 联合唯一 + `Files.Id` 自增；无 UUID。
`Files.Id` 随会话/库迁移可能变，**不能直接当 Asset ID**。

### 1.1 落地方案：FileAssetMap 映射表（推荐）

在 Cleaner 库新增（v2 迁移，跟随 Cleaner 自己的迁移机制，不动 Platform）：

```sql
-- Cleaner 侧新表（schema v2）
CREATE TABLE IF NOT EXISTS FileAssetMap (
    file_id      INTEGER PRIMARY KEY,          -- Files.Id
    asset_id     TEXT    NOT NULL,             -- Platform AssetId (UUIDv7 字符串, canonical)
    content_id   TEXT    NULL,                 -- sha256:<hex>（有哈希时回填，可空）
    mapped_at    TEXT    NOT NULL,             -- yyyy-MM-dd HH:mm:ss.fff
    FOREIGN KEY (file_id) REFERENCES Files(Id) ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS UX_FileAssetMap_AssetId ON FileAssetMap(asset_id);
```

- **Asset ID 生成时机**：首次接入/迁移时为每个 Files 行生成 UUIDv7，一次写入、永不改写。
- **路径无关性**：移动文件时 `Files.Id` 不变 → `asset_id` 不变 → 身份不丢（这正是宪法 4.1 的要求）。
- 反查路径：`asset_id → file_id → Files`（1:1，映射表为主键约束）。

### 1.2 内容身份映射

`Files.FileHash`（SHA-256 hex，可空）→ Platform `ContentIdentity.Hash`。
Content ID 规范串 = `sha256:<FileHash>`。**哈希可空 = HashStatus.Pending**，与 Cleaner 的
`CountFilesNeedingHash`/`SetFileHash` 增量机制天然对齐（Stage 0 实测 3.2 第 3 条）。

### 1.3 库引用映射

`Libraries.Id`（INTEGER）→ Platform `LibraryRef.LibraryId`（文本化 `cleaner-lib-{Id}` 或 Id.ToString()）。
**Platform 不复制库数据**，只存引用。

## 2. 接入点清单（按施工顺序）

### W1. Platform 客户端封装（Core/Platform/PlatformGateway.cs）

职责：封装 `WEN.Audio.SDK.PlatformClient` 生命周期（连接/注册/重连/降级）。

```csharp
public interface IPlatformGateway
{
    bool IsConnected { get; }
    Task<bool> TryConnectAsync(CancellationToken ct);   // 失败返回 false，不抛（降级）
    Task PublishFileCreatedAsync(long fileId, CancellationToken ct);
    Task ReportMoveAsync(long fileId, string oldPath, string newPath, string operationId, CancellationToken ct);
    Task AcceptTasksAsync(CancellationToken ct);        // 接单循环
}
```

- 连接串：管道名 `WEN.Audio.Platform.v1`；令牌来自 `RegisterApplication`。
- **降级策略**：任何 Platform 异常只记日志（Cleaner 现有日志体系），禁止冒泡到 UI 线程（宪法：产品独立性）。
- 手工开关：App 设置项 `PlatformIntegrationEnabled`（默认 false，灰度用）。

### W2. 扫描路径接入（Scanner/AudioScanService.cs 之后）

在扫描落库（`AddFile`/`UpsertMergedFile` 之后）追加非阻塞发布：

```
扫描发现文件 → 现有 AddFile(...) 流程
            → 若 IsNewFile 且 Platform 已连接:
                 gateway.PublishFileCreatedAsync(fileId)   // fire-and-forget + 队列
```

要求：
- 用**有界队列 + 后台消费者**，不得拖慢扫描主循环（Cleaner 有 30 万行级扫描性能基线，施工后回归）。
- 队列丢失（进程退出）允许：Platform 侧游标补拉 + 下次接入时对账补偿（§5）。

### W3. 文件移动/重命名接入（Files/FileMoveService.cs、FileMoveWorkflow）

物理移动成功后（Cleaner 自己完成移动，**Platform 不擅自动文件**——宪法 1.5）：

```
FileMoveService 移动成功 → UpdateFileBasicInfo/Status 更新后
   → gateway.ReportMoveAsync(fileId, oldPath, newPath, batchId)
   → 内部: UpdateAssetLocation(assetId, newPath, oldPath)  + 发 AssetMoved 事件
```

- `operationId` 用 Cleaner 的 `Operations.BatchId`（跨系统对账键，实测 Operations 表有 BatchId 列）。
- **失败不阻塞**：Platform 上报失败只记日志，本地操作不回滚。

### W4. 任务接收（宪法 7：Cleaner 是执行方）

```
后台循环: ListPendingTasks() → 过滤 targetApp == 本应用
   → AcceptTask(taskId)
   → UpdateTaskStatus(Running)
   → 执行（复用现有 Jobs/OperationGate 检查点机制）
   → 每项: ReportOperation(...)          // 逐项操作登记
   → CompleteTask(result, idempotencyKey) // 幂等
```

- 幂等键策略：`taskId + attempt`，崩溃重试同键重放返回首次结果。
- 部分完成：`successCount/failureCount/skippedCount` 逐项统计（宪法 7.3：IsPartial 区分）。

### W5. 事件订阅与降噪

- 订阅后只处理与 Cleaner 资产相关的事件；`AssetMoved` 核对 path 已一致 → 跳过（防自重放）。
- LoopGuard：由 Platform 侧拦截自动循环，Cleaner 不得对事件再做"无条件自动再整理"。

## 3. 数据库迁移（Cleaner 侧 schema v2）

- 在 Cleaner 现有迁移点追加（`DatabaseSchema.cs` 的既有机制），只执行 §1.1 的 CREATE TABLE。
- 迁移幂等：`CREATE TABLE IF NOT EXISTS` + 唯一索引。
- 迁移后批处理：`INSERT OR IGNORE INTO FileAssetMap(file_id, asset_id, mapped_at) SELECT Id, <uuid>, ... FROM Files;`
  （分批 5000 行/批，每批独立事务，537,953 行真实库预计秒级）。
- **回滚**：删新表即可（`DROP TABLE FileAssetMap`），Files 核心数据零影响。

## 4. 测试要求（RED-CHECK，继承 Cleaner 纪律）

新增测试项目（或在现有 Tests 工程新增目录）`Tests/PlatformIntegration/`：

| # | 测试 | 断言 |
|---|------|------|
| T1 | 身份生成 | FileAssetMap 覆盖所有 Files 行；asset_id 全库唯一、UUIDv7 格式 |
| T2 | 移动身份保持 | 模拟移动后 `asset_id` 不变，`Assets.Location.Path` 更新 |
| T3 | 内容身份 | `FileHash` 有值时 Content ID = `sha256:<hash>`；空值 = Pending |
| T4 | 事件发布 | 扫描/移动后 Platform events 表出现对应事件（用 Platform 测试夹具库，**禁连真实库**） |
| T5 | 降级 | PlatformHost 不在时全部接入功能返回 false/记日志，不影响主流程 |
| T6 | 任务闭环 | MockLibrary 风格端到端：CreateTask → Cleaner 接单 → CompleteTask → 7 项一致性 |
| T7 | 性能回归 | 30 万行规模 Benchmarks 复跑，接入点开销 < 2%（对齐现有基线） |
| T8 | 迁移 | v1→v2 迁移后 Files 行数/哈希/路径零变化 |

**测试纪律**：测试一律用 `WEN.Audio.Fixtures` 合成 WAV + 临时 Platform 库；
**禁止**测试写入 `E:\WEN Sound Cleaner Data\`（宪法：测试不得污染真实库）。

## 5. 对账与补偿（不丢消息的最后防线）

- Platform 事件不丢（事件溯源），Cleaner 侧发送失败允许丢失。
- 补偿：Cleaner 启动接入时 `GetMaxSequence/游标补拉` → 重放缺失事件 → 本地状态对齐。
- 反向对账：`Operations.BatchId` 与 Platform `operationId` 双写，冲突以 Platform 事件流为准。

## 6. 验收标准（Definition of Done）

1. `[ ]` schema v2 迁移在真实库副本上验证通过（先备份，再迁移，再比对行数/抽样校验）。
2. `[ ]` T1-T8 全部通过，0 警告 0 错误。
3. `[ ]` 30 万行 Benchmarks 无回归（或回归 <2% 并说明）。
4. `[ ]` Platform 未启动时 Cleaner 全部现有功能测试（680+204）保持全绿。
5. `[ ]` 与 `tools/MockCleaner.exe` 完成一次端到端联调，报告归档。

## 7. 明确不做（防止过度设计）

- 不做 Cleaner → Platform 的数据库直写（同步只走事件协议）。
- 不做 UCS 强制目录（ADR-003：可选）。
- 不改 `Files.LibraryId/FullPath` 联合唯一语义（537,953 行依赖它）。
- 不做 UI 大改：接入状态只在设置页/托盘展示（连接状态机见《状态机规范》§6）。

## 8. 风险登记

| 风险 | 缓解 |
|------|------|
| 本机硬件不稳（历史蓝屏） | 大规模 IO 测试延后；万级中量基准先行并如实记录 |
| 真实库迁移出错 | 先备份再迁移；只加表删表回滚 |
| 双写放大扫描耗时 | 有界队列+异步；T7 性能回归门禁 |
| 旧版本 Cleaner 并发写 | 队列串行 + 幂等键；冲突以 Platform 事件为准 |
