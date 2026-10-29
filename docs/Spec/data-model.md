# WEN Audio Platform 1.2 — 数据模型规范

> 版本：1.2.0 ｜ 协议：1.2（最低客户端 1.0）｜ Schema：3 ｜ 状态：1.x 内冻结，1.2 为增量扩展
> 1.2 增量：新增 `FileId` / `LocationId` / `AssetFileRecord`（ADR-012），既有字段语义不变
>
> 本文档是 Platform 的**唯一权威数据模型定义**。实现以 `src/WEN.Audio.Contracts/AssetModel.cs` 为准；
> 若两者冲突，以代码为准并修订本文档。

## 1. 设计原则（宪法第 4/5 部分的落地）

| # | 原则 | 落地方式 |
|---|------|----------|
| 1 | **身份不可丢失**（4.1） | `Asset.AssetId` 为 UUIDv7，创建后永不变更、永不复用 |
| 2 | **路径不是身份**（4.4） | 路径只存在于 `AssetLocation`，一个资产可有 0..n 个位置 |
| 3 | **内容身份**（4.2） | `ContentIdentity.Hash` = SHA-256；`ContentId = sha256:<hex>`（规范字符串形式） |
| 4 | **版本与派生**（4.3/1.4） | `AssetVersion` 记录变化原因；`SourceAssetId` 指向派生来源，不得覆盖 |
| 5 | **未知字段不丢弃**（ADR-010） | `Asset.Extensions` 保留无法识别的字段原文 |
| 6 | **元数据归属**（5.1） | `MetadataSource` 标明每个字段级来源；AI 推断不得冒充用户确认 |

## 2. 核心对象

### 2.1 Asset（公共资产对象）

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| `assetId` | AssetId (UUIDv7) | 是 | 平台统一身份，路径无关 |
| `content` | ContentIdentity | 是 | 内容身份（哈希+状态） |
| `locations` | AssetLocation[] | 是 | 物理位置列表（可为空=位置未知但身份存在） |
| `state` | AssetState | 是 | 资产级状态（见《状态机规范》） |
| `sourceAssetId` | AssetId? | 否 | 派生资产来源（宪法 1.4） |
| `parentAssetId` | AssetId? | 否 | 父资产（PartOf 关系快捷字段） |
| `currentVersion` | AssetVersion? | 否 | 当前版本 |
| `relationships` | AssetRelationship[] | 是 | 与其他资产的关系 |
| `metadata` | AssetMetadata | 是 | 应用/扫描元数据（含来源标注） |
| `user` | UserMetadata | 是 | 用户确认元数据（与 metadata 分离，用户确认优先） |
| `libraries` | LibraryRef[] | 是 | 归属库引用（Cleaner LibraryId 的映射） |
| `createdAt` / `updatedAt` | ISO-8601 | 是 | UTC |
| `extensions` | map<string,任意>? | 否 | 未知/扩展字段保留原文 |

`primaryPath` 为计算字段：优先 `IsPrimary=true` 的位置，否则第一个位置。

### 2.2 ContentIdentity（内容身份）

| 字段 | 类型 | 说明 |
|------|------|------|
| `hash` | string? | 64 位小写十六进制 SHA-256；未计算为 null |
| `algorithm` | enum | 仅 `Sha256`（预留扩展） |
| `status` | HashStatus | Pending / Computing / Computed / Failed |
| `computedAt` | ISO-8601? | 计算完成时间 |

`contentId` 计算字段（线格式输出）：仅当 `status=Computed` 且 hash 非空时为 `sha256:<hash>`，否则按 null 省略。
**用途**：内容去重、跨路径识别同一内容；同名不同内容、不同名同内容均以此区分。

### 2.3 AssetLocation（物理位置）

| 字段 | 类型 | 说明 |
|------|------|------|
| `path` | string (必填) | 完整物理路径。**不是身份** |
| `volumeId` | string? | 卷标识（盘符/卷 GUID），用于离线盘判定（宪法 4.5：硬盘未连接不得判 Deleted） |
| `state` | LocationState | Active / Stale / OfflineVolume |
| `firstSeen` / `lastVerified` | ISO-8601 | 首次发现 / 最近验证存在 |
| `isPrimary` | bool | 是否主位置（恰好一个为 true） |
| `fileSize` | long? | 最近一次验证时的文件大小 |
| `modifiedTime` | ISO-8601? | 文件 mtime（变化检测线索，非权威） |

### 2.4 AssetVersion（资产版本）

| 字段 | 类型 | 说明 |
|------|------|------|
| `versionId` | string (必填) | 版本记录 ID |
| `assetId` | AssetId (必填) | 所属资产 |
| `versionNumber` | int | 从 1 递增 |
| `changeReason` | VersionChangeReason | Initial / ContentChanged / MetadataChanged / PathChanged / Derived / Restored |
| `contentSnapshot` | ContentIdentity (必填) | 该版本时刻的内容身份快照 |
| `sourceAssetId` | AssetId? | 派生来源（宪法 1.4 Source Asset ID） |
| `processingTool` / `processedAt` / `processingParameters` | - | 处理工具与参数（插件/DAW 溯源） |
| `operationId` / `taskId` | string? | 关联的操作与任务（审计闭环） |

**关键规则**：路径变化（PathChanged）**不产生新版本的文件内容**，只更新 location；
内容变化（ContentChanged）必须带 `contentSnapshot`；派生（Derived）必须带 `sourceAssetId`。

### 2.5a FileId / LocationId / AssetFileRecord（1.2 / ADR-012）

| 对象 | 字段 | 说明 |
|------|------|------|
| `FileId` | UUIDv7 字符串 | **物理文件身份**。分配后不变：重命名、移动、换盘都保持同一 FileId |
| `LocationId` | UUIDv7 字符串 | **位置身份**：一次"某文件在某路径"的事实。位置变化产生新值，旧值留作历史 |
| `AssetFileRecord` | `fileId, assetId, locationId, path, state, contentHash?, fileSize?, createdAt, updatedAt` | 映射行（存 `asset_file_map`） |
| `AssetFileState` | `Active / Missing / Superseded / OfflineVolume` | 当前 / 缺失 / 历史 / 卷离线 |

基数关系：`Asset 1 — N File`（同一内容的多个物理副本），`File 1 — N Location`（历史位置）。
任一时刻每个文件只有一条 `Active`；同一路径同一时刻只能绑定一个文件（部分唯一索引保证）。

规则：

- 路径**不是**身份：`path` 只用于定位，重命名不改变 `FileId`。
- 文件暂时不可访问 → 状态置 `Missing`，**身份与元数据保留**，不得据此删除资产。
- 路径已绑定到另一个资产 → 拒绝（`ASSET_FILE_PATH_CONFLICT`），不静默改绑。

### 2.5b AssetRelationship（资产关系）

| 字段 | 类型 | 说明 |
|------|------|------|
| `relationshipId` | string (必填) | 关系 ID |
| `fromAssetId` / `toAssetId` | AssetId (必填) | 关系两端 |
| `kind` | RelationshipKind | VersionOf / DerivedFrom / DuplicateOf / AlternateOf / PartOf / RelatedTo |
| `taskId` | string? | 由哪个任务建立（可审计） |

### 2.6 LibraryRef（库引用）

Platform **不复制库业务数据**，只保存引用：`libraryId`（外部库 ID，如 Cleaner `Libraries.Id` 文本化）、
`name`（缓存展示）、`sourceApplicationId`（来源应用）。权威库数据仍在来源应用。

### 2.7 AssetDraft（创建输入）/ AssetSearchQuery（检索输入）/ PagedResult（分页）

- `AssetDraft`：`locations[]`（至少一个）、`contentHash`、`hashStatus`、`metadata`、`user`、`sourceAssetId`、`libraries`、`initialState`。
- `AssetSearchQuery`：`text`/`fileName`（模糊 LIKE，path 用 COLLATE NOCASE）、`contentId`、`assetId`、
  `states[]`、`libraryIds[]`、`tag`、`categoryId`、`page`（从 1 起）、`pageSize`（默认 50，上限 500）。
  - 1.2 起 `libraryIds[]` 与 `categoryId` **真的生效**（此前契约里有、存储层静默忽略）。
  - 它们是按 `document` 原文 LIKE 匹配实现的，**非索引加速**；数据量大时应改为独立投影列。
- `PagedResult<T>`：`items`、`totalCount`、`page`、`pageSize`。

### 2.8 与 Cleaner 数据模型的映射（实测基础，Stage 0 审计）

| Platform | Cleaner（实测） | 映射说明 |
|----------|-----------------|----------|
| `AssetId` (UUIDv7) | 无（`Id` 自增 + `(LibraryId, FullPath)` 身份） | Cleaner 增列或映射表落地，见施工单 |
| `ContentIdentity.Hash` | `Files.FileHash`（SHA-256，可空） | 直映射；空=未计算 |
| `LibraryRef.LibraryId` | `Libraries.Id` | 文本化引用 |
| `AssetLocation.Path` | `Files.FullPath` | 位置，非身份 |
| Platform 无对等 | `Files.LibraryId` | 库归属经 LibraryRef 表达 |
| `FileId` (UUIDv7) | `Files.Id`（自增整数） | **需 Cleaner 增一列存 FileId**（后续阶段），不重建表 |
| `LocationId` | 无（`FullPath` 即位置） | 由 Platform 分配，Cleaner 侧仅需在移动/重命名时上报 |

## 3. 序列化约定（JsonDefaults.Wire）

- **属性名**：camelCase；解析时大小写不敏感。
- **枚举**：字符串，**枚举值为 PascalCase**（`JsonStringEnumConverter` 默认行为，契约测试冻结），
  如 `"Available"`、`"Sha256"`、`"Computed"`。
- **ID 类型**：`AssetId`/`ContentId`/`StringId` 序列化为规范字符串（转换器注册见 `IdConverters.cs`）。
- **null 字段**：写出时省略（`WhenWritingNull`）。
- **时间**：ISO-8601 `DateTimeOffset`（.NET 默认 round-trip "O" 格式）。
- **Payload/参数容器**：`JsonObject`（System.Text.Json.Nodes）。

## 4. 不变量（INV）

| 编号 | 不变量 | 违反时 |
|------|--------|--------|
| INV-1 | AssetId 全库唯一，创建后不变不复用 | `ASSET_ALREADY_EXISTS` / 拒绝写入 |
| INV-2 | 每个资产至多一个 `isPrimary=true` 的位置 | 创建/更新时拒绝或重排 |
| INV-3 | `contentId` 仅在 Computed 时非空 | 协议层校验 |
| INV-4 | `extension` 字段必须原文保留 | 反序列化保碑（ADR-010） |
| INV-5 | AI 来源元数据必须标 `MetadataSource.Ai` | 禁止冒充 User |
| INV-6 | `hash_status != Computed` 时 hash 不得作为去重依据 | 应用层约定 |
| INV-7 | 同一路径任一时刻只有一条 `Active` 文件绑定（1.2） | 部分唯一索引拒绝 |
| INV-8 | 移动/重命名不得改变 `FileId`（1.2） | `MoveAssetFile` 复用 fileId；测试覆盖 |
| INV-9 | 历史位置行永久保留，不得因更新而删除（1.2） | 迁移只新增行，不物理删除 |
