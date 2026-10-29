# ADR-012：公共文件身份（FileId / LocationId）

- 状态：已采纳（实现于 1.2）
- 日期：2026-10-29
- 关联：ADR-006（资产身份）、ADR-011（通用域接口）、施工总指令第 4 章

## 背景

1.1 之前 Platform 只有 `AssetId`（逻辑资产）、`ContentId`（内容哈希）与「路径」。
缺失的是中间一层：**具体那个物理文件**。

真实场景暴露了问题：

- Cleaner 查重时，一个资产本来就可能有**多份物理副本**（不同盘、不同包）。只有 AssetId 无法区分"是哪一份"。
- 重命名或移动后，路径变了。Platform 只能靠"路径 + 哈希"去猜是不是同一个文件，而猜错就会产生重复资产或丢失关联。
- Library 的批量重命名（V3）要能证明"改名前后还是同一个文件"，否则无法安全回写索引。

## 决策

### 1. 定义两种新身份

| 身份 | 含义 | 生命周期 |
|------|------|----------|
| `FileId` | 一个具体物理文件 | 分配后**永不改变**，随文件走到底 |
| `LocationId` | "某文件在某条路径"这一**事实** | 位置变化即产生新值；旧值作为历史保留 |

- 两者都是 UUIDv7 裸字符串（线格式与 `AssetId` 一致，前缀 `file:`/`loc:` 仅用于日志与显示）。
- 关系：`Asset 1 —— N File`，`File 1 —— N Location（历史）`，任一时刻只有一条 `Active`。

### 2. 只新增映射表，不新建公共 files 表

`asset_file_map`（Schema v3）：

| 列 | 说明 |
|----|------|
| `location_id` TEXT PK | 位置身份 |
| `file_id` TEXT NOT NULL | 文件身份（同一文件多行共用） |
| `asset_id` TEXT NOT NULL | 所属资产 |
| `path` TEXT NOT NULL COLLATE NOCASE | 路径（定位用，不是身份） |
| `state` INTEGER NOT NULL | 0=Active 1=Missing 2=Superseded 3=OfflineVolume |
| `content_hash` / `file_size` | 可选，字节级线索 |
| `created_at` / `updated_at` | ISO-8601 |

索引：`ix_afm_file`、`ix_afm_asset`，以及**部分唯一索引** `ux_afm_active_path ON asset_file_map(path) WHERE state = 0`
——保证同一路径同一时刻只绑定一个文件，历史行不受限。

**为什么这不是"公共 files 表"**：它不复制应用的文件清单，不存文件名以外的事实，也不接管
"这个文件归谁管"。应用自己的 files 表继续存在、继续是业务权威；这里只保存 Platform 侧分配的身份与对应关系。

### 3. 语义规则

| 动作 | AssetId | FileId | LocationId | 历史 |
|------|---------|--------|-----------|------|
| 首次绑定路径 | 不变 | 新建 | 新建 | — |
| 重命名（同目录） | 不变 | **不变** | 新建 | 旧行 → Superseded |
| 移动到另一路径/盘 | 不变 | **不变** | 新建 | 旧行 → Superseded |
| 同一内容出现第二份副本 | 不变 | **新建** | 新建 | — |
| 文件暂时不可访问 | 不变 | 不变 | 不变 | 状态 → Missing |
| 卷离线 | 不变 | 不变 | 不变 | 状态 → OfflineVolume |

冲突处理：路径已被绑定到另一个资产时，`BindAssetFile` 返回 `ASSET_FILE_PATH_CONFLICT`，
**绝不静默改绑**。改绑必须由应用显式处理（先解绑或走迁移），把决定权留在业务侧。

### 4. 能力与授权

| 方法 | 所需能力 |
|------|----------|
| `BindAssetFile` | AssetManagement / Organize / Scan |
| `MoveAssetFile` | Rename / Move / Organize / AssetManagement |
| `ListAssetFiles`、`GetAssetFileByPath` | Search / Resolve / AssetManagement / Scan / Organize |

### 5. 事件

`MoveAssetFile` 按 `isRename` 分别发出 `AssetRenamed` / `AssetMoved`（`isRename` 省略时由平台
按新旧目录是否相同自行判定，避免调用方漏传就把改名误报成移动），载荷包含
`fileId`、`locationId`、`previousLocationId`、`previousPath`、`newPath`、`isRename`、`operationId`。
接收方据此更新自己的位置记录，**不得**据此改变 AssetId。

## 后果

- 好处：重命名/移动后身份可证明；Library V3 批量重命名有了同步锚点；Cleaner 的多副本查重有了身份基础。
- 代价：应用需要多存一个 `FileId`（一列，不是重建表）；Platform 多一张表与两条索引。
- 明确不做：不接管应用的文件清单，不存文件内容，不判断"哪个副本该删"——那是 Cleaner 的业务。

## 未决

- 指纹（Fingerprint）与音频 PCM 哈希仍未实现；当前只有字节级 SHA-256 线索。相似度判定继续留在 Cleaner。
- `Package`（素材包）实体仍未建模，包级关系暂由 `asset_relationships` + 应用侧数据表达。
