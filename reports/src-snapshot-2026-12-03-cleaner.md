# 源码快照 — WEN Sound Cleaner 的 Platform 接入层（2026-12-03，闭环 4 用）

> 只读导出，未修改任何文件，未打开任何 `.db`。
> 仓库：`E:\项目\WEN Sound Cleaner\src` @ `e0b980f`（main，工作区干净）。

## 目录

| # | 文件 | 行数 | sha256 |
|---:|---|---:|---|
| 1 | `src/WENSoundCleaner.Core/Database/DatabaseSchema.cs` | 256 | `8f560f1ce45c` |
| 2 | `src/WENSoundCleaner.Core/Platform/FileAssetMapStore.cs` | 426 | `c0422645169b` |
| 3 | `src/WENSoundCleaner.Core/Platform/PlatformGateway.cs` | 1164 | `0bbef5211ac5` |
| 4 | `src/WENSoundCleaner.Core/Platform/PlatformIntegrationOptions.cs` | 138 | `397174a31dab` |
| 5 | `src/WENSoundCleaner.Core/Platform/AssetIdentity.cs` | 97 | `75287bab7e8b` |
| 6 | `src/WENSoundCleaner.Core/Platform/AssetIdentityMaintenance.cs` | 52 | `175f19cc04f4` |
| 7 | `src/WENSoundCleaner.App/Services/AppServices.cs` | 571 | `a630b5d16e8a` |
| 8 | `tests/WENSoundCleaner.Tests/AppPathsTests.cs` | 62 | `6ec0b1d18ba4` |

---

## 1. `src/WENSoundCleaner.Core/Database/DatabaseSchema.cs`

- 行数：256 ／ sha256(前12)：`8f560f1ce45c`
- 作用：FileAssetMap 的建表与 v3 迁移都在这里（S1-4 的 ON DELETE CASCADE 就在本文件）

```csharp
namespace WENSoundCleaner.Core.Database;

/// <summary>
/// 数据库结构定义（DDL）。
///
/// 所有语句都带 IF NOT EXISTS，因此可以重复执行而不会因为
/// 表或索引已经存在而报错。
///
/// 结构版本号记录在 SQLite 内置的 PRAGMA user_version 中，
/// 这样就不需要额外建一张版本表。
///
/// ============================================================
/// 【版本号必须【最后】才写，不能和建表语句混在一起】
/// ============================================================
/// 原来是「建表脚本末尾顺手 PRAGMA user_version = 1」。加了 v2 之后这个写法是错的：
///
///   CREATE TABLE IF NOT EXISTS 对【已经存在】的表是一个空操作 ——
///   它【不会】给老表补上新列。
///
/// 于是对一个 v1 的老库执行「建表脚本 + 顺手写版本号」，结果就是：
/// 表还是老样子（没有新列），版本号却已经是 2。
/// 数据库从此对外宣称自己是 v2，而实际上缺列 —— 而且【再也不会】被修，
/// 因为所有「该不该升级」的判断都会看到版本号已经是最新的。
///
/// 所以本文件把两件事拆开：
///   · <see cref="CreateSql"/>      —— 只建表建索引，不碰版本号；
///   · <see cref="ColumnAdditions"/> —— 给老表补列，逐列判断，可重复执行；
///   · <see cref="SetVersionSql"/>   —— 全部弄完之后才写版本号。
/// 由 <see cref="DatabaseService.Initialize"/> 按这个顺序执行。
///
/// 判断依据是「这一列在不在」而不是「版本号是多少」，所以即使上次升级
/// 在中途被打断（列加了一半、版本号还没写），下一次启动也会自己补齐。
/// </summary>
internal static class DatabaseSchema
{
    /// <summary>
    /// 当前结构版本。
    ///
    /// v1 → v2：给 Files 补 Bitrate、给 Operations 补 FileCount（见 <see cref="ColumnAdditions"/>）。
    /// v2 → v3：新增 FileAssetMap 表（生态接入：Cleaner 文件 ↔ Platform 资产身份映射）。
    ///          ⚠️ 纯【增表】，不改动 Files / Libraries / Operations 的任何列。
    /// </summary>
    public const int Version = 3;

    /// <summary>
    /// 建表与建索引的完整脚本。
    ///
    /// ⚠️ 这里【不含】版本号写入，见类型注释。
    /// </summary>
    public static readonly string CreateSql = """
        -- ============================================================
        -- Libraries：音频库（用户选择的根文件夹）
        -- ============================================================
        CREATE TABLE IF NOT EXISTS Libraries (
            Id          INTEGER PRIMARY KEY AUTOINCREMENT,
            Name        TEXT    NOT NULL,
            RootPath    TEXT    NOT NULL COLLATE NOCASE,
            CreatedTime TEXT    NOT NULL,
            UpdatedTime TEXT    NOT NULL,
            CONSTRAINT CK_Libraries_Name_NotEmpty     CHECK (length(trim(Name))     > 0),
            CONSTRAINT CK_Libraries_RootPath_NotEmpty CHECK (length(trim(RootPath)) > 0)
        );

        -- 同一个根文件夹不允许重复添加为两个音频库
        CREATE UNIQUE INDEX IF NOT EXISTS UX_Libraries_RootPath
            ON Libraries (RootPath);

        -- ============================================================
        -- Files：音频文件记录
        -- ============================================================
        CREATE TABLE IF NOT EXISTS Files (
            Id           INTEGER PRIMARY KEY AUTOINCREMENT,
            LibraryId    INTEGER NOT NULL,
            FullPath     TEXT    NOT NULL COLLATE NOCASE,
            Filename     TEXT    NOT NULL,
            Extension    TEXT    NOT NULL,
            FileSize     INTEGER NOT NULL,
            ModifiedTime TEXT    NOT NULL,
            Duration     REAL        NULL,
            SampleRate   INTEGER     NULL,
            BitDepth     INTEGER     NULL,
            Channels     INTEGER     NULL,
            Format       TEXT        NULL,
            Bitrate      INTEGER     NULL,
            FileHash     TEXT        NULL,
            Status       TEXT    NOT NULL DEFAULT 'ACTIVE',
            CreatedTime  TEXT    NOT NULL,
            UpdatedTime  TEXT    NOT NULL,

            CONSTRAINT FK_Files_Libraries
                FOREIGN KEY (LibraryId) REFERENCES Libraries (Id) ON DELETE CASCADE,
            CONSTRAINT CK_Files_Status
                CHECK (Status IN ('ACTIVE', 'MISSING', 'UNREADABLE', 'DELETED')),
            CONSTRAINT CK_Files_FileSize
                CHECK (FileSize >= 0)
        );

        -- 同一个音频库内，同一个路径只能有一条记录
        CREATE UNIQUE INDEX IF NOT EXISTS UX_Files_LibraryId_FullPath
            ON Files (LibraryId, FullPath);

        CREATE INDEX IF NOT EXISTS IX_Files_LibraryId ON Files (LibraryId);
        CREATE INDEX IF NOT EXISTS IX_Files_FileHash  ON Files (FileHash);
        CREATE INDEX IF NOT EXISTS IX_Files_Status    ON Files (Status);

        -- ============================================================
        -- Operations：操作日志（一行 = 对一个文件的一次操作）
        -- ============================================================
        CREATE TABLE IF NOT EXISTS Operations (
            Id            INTEGER PRIMARY KEY AUTOINCREMENT,
            BatchId       TEXT    NOT NULL,
            OperationType TEXT    NOT NULL,
            OperatedTime  TEXT    NOT NULL,
            OriginalPath  TEXT        NULL,
            TargetPath    TEXT        NULL,
            FileStatus    TEXT        NULL,
            FileSize      INTEGER     NULL,
            FileCount     INTEGER     NULL,
            Note          TEXT        NULL,

            CONSTRAINT CK_Operations_BatchId_NotEmpty
                CHECK (length(trim(BatchId)) > 0),
            CONSTRAINT CK_Operations_Type_NotEmpty
                CHECK (length(trim(OperationType)) > 0),
            CONSTRAINT CK_Operations_FileSize
                CHECK (FileSize IS NULL OR FileSize >= 0)
        );

        CREATE INDEX IF NOT EXISTS IX_Operations_BatchId      ON Operations (BatchId);
        CREATE INDEX IF NOT EXISTS IX_Operations_OperatedTime ON Operations (OperatedTime);

        -- ============================================================
        -- FileAssetMap：Cleaner 文件记录 ↔ WEN Audio Platform 资产身份
        -- ============================================================
        -- 这张表【只】解决一个问题：让一个 Cleaner 文件记录拥有一个在 Platform
        -- 上稳定、路径无关的身份。
        --
        -- ⚠️ 为什么不能直接用 Files.Id 当资产身份：
        --    Files.Id 是自增主键，它的值取决于「什么时候插入的」。
        --    一旦用户删掉某个库再重新添加（或者把库迁到另一台机器重建），
        --    同一个物理文件的 Files.Id 就会变成另一个数字 —— 身份就丢了。
        --    而 Platform 的宪法第一条就是「资产身份不可丢失」。
        --    所以身份必须存在【另一张表】里，并且一次生成、永不改写。
        --
        -- ⚠️ 为什么是独立一张表而不是给 Files 加一列：
        --    施工单要求「只增列/增表/增索引；禁止修改 Files/Libraries/Operations
        --    现有列语义」。给 Files 加一列会改变这张核心表的结构，而这张表有
        --    537,953 行真实数据、被 7 个索引和全部查询依赖。独立表把风险
        --    限制在「多一张空表」这个范围内 —— 回退只需要 DROP 它。
        --
        -- ⚠️ ON DELETE CASCADE：删掉一个音频库时 Files 记录会级联删除
        --    （见 FK_Files_Libraries），这里的映射必须跟着走，否则会留下
        --    一批指向已不存在文件的孤儿身份。本项目连接串启用了
        --    Foreign Keys=True（见 DatabaseService），所以级联是真实生效的。
        --
        -- ============================================================
        -- ⭐⭐ 为什么是【两个】资产 ID 列（对 Platform 施工单 §1.1 的偏离）
        -- ============================================================
        -- Platform 施工单 §1.1 只设计了一个 asset_id 列，并写明「首次接入时为
        -- 每个 Files 行生成 UUIDv7」。但读 Platform 真实源码后确认：
        --
        --     PlatformServices.CreateAssetAsync(...)  { var asset = new Asset { AssetId = AssetId.New(), ... } }
        --     AssetDraft 里【没有】assetId 字段
        --
        -- 也就是说 Platform 上的资产身份【由 Platform 自己生成】，客户端无法指定。
        -- 而用户施工单第四节明确要求「必须严格区分：Cleaner 原有 File ID、
        -- Platform Asset ID、Content ID……」。
        --
        -- 所以拆成两列，各自表达一件不同的事：
        --   · asset_id          = Cleaner 侧的稳定身份。立即全量生成、永不改写、
        --                         与路径无关。它的作用是「身份不可丢失」这条
        --                         宪法要求，且不依赖 Platform 是否在线。
        --   · platform_asset_id = Platform 真正生成的那个 AssetId。只有在
        --                         CreateAsset 成功之后才有值，未接入时为 NULL。
        --
        -- 好处：53.7 万个文件不必为了「有个身份」而先做 53.7 万次 RPC；
        --       真正与 Platform 交互时（移动/删除/哈希完成）才按需创建，
        --       并把它回填到 platform_asset_id。两者一一对应，语义不混。
        CREATE TABLE IF NOT EXISTS FileAssetMap (
            -- Files.Id。一个 Cleaner 文件记录最多有一行映射。
            file_id            INTEGER PRIMARY KEY,

            -- Cleaner 侧稳定资产身份（UUIDv7 的 canonical 字符串，无前缀）。
            -- ⚠️ 一次生成、永不改写：文件移动 / 重命名 / 换目录都不改变它。
            asset_id           TEXT    NOT NULL,

            -- Platform 侧资产身份（Platform 的 CreateAsset 返回，UUIDv7）。
            -- 未在 Platform 上创建资产时为 NULL —— 这是【正常状态】，
            -- 不是错误：绝大多数文件永远不会变化，也就不需要 Platform 资产。
            platform_asset_id  TEXT        NULL,

            -- 内容身份，规范串 sha256:<64位小写hex>；未算哈希时为 NULL。
            -- 它是【内容】身份，和 asset_id（【实例】身份）是两件事：
            -- 两份内容完全相同的文件，content_id 相同，但 asset_id 必须不同。
            content_id         TEXT        NULL,

            -- 映射建立时间（yyyy-MM-dd HH:mm:ss.fff，与全库时间约定一致）。
            mapped_at          TEXT    NOT NULL,

            CONSTRAINT FK_FileAssetMap_Files
                FOREIGN KEY (file_id) REFERENCES Files (Id) ON DELETE CASCADE,

            CONSTRAINT CK_FileAssetMap_AssetId_NotEmpty
                CHECK (length(trim(asset_id)) > 0)
        );

        -- 一个 Cleaner 稳定身份只能对应一个文件记录（1:1）。
        CREATE UNIQUE INDEX IF NOT EXISTS UX_FileAssetMap_AssetId
            ON FileAssetMap (asset_id);

        -- 一个 Platform 资产也只能对应一个文件记录（1:1）。
        -- 部分索引：只约束【已经有 Platform 资产】的那些行。
        CREATE UNIQUE INDEX IF NOT EXISTS UX_FileAssetMap_PlatformAssetId
            ON FileAssetMap (platform_asset_id)
            WHERE platform_asset_id IS NOT NULL;
        """;

    /// <summary>
    /// 给【已经存在的老表】补列（v1 → v2）。
    ///
    /// SQLite 没有「ADD COLUMN IF NOT EXISTS」，所以每条语句能不能执行
    /// 由调用方先查 <c>PRAGMA table_info</c> 决定 —— 见
    /// <see cref="DatabaseService.Initialize"/>。
    ///
    /// ⚠️ ALTER TABLE ADD COLUMN 加出来的列在物理上排在【最后】，
    /// 而新建的库里它在 <see cref="CreateSql"/> 写的位置。
    /// 两种库的列顺序因此不同 —— 这没问题，因为所有查询都是显式列名
    /// （见 DatabaseService.FileColumns），从不依赖物理顺序。
    ///
    /// 两列都是可空的，所以加列是纯元数据操作：不重写任何已有行，
    /// 53 万行的库也是瞬间完成。
    /// </summary>
    public static readonly IReadOnlyList<ColumnAddition> ColumnAdditions =
    [
        new(
            Table: "Files",
            Column: "Bitrate",
            Sql: "ALTER TABLE Files ADD COLUMN Bitrate INTEGER NULL;"),

        new(
            Table: "Operations",
            Column: "FileCount",
            Sql: "ALTER TABLE Operations ADD COLUMN FileCount INTEGER NULL;"),
    ];

    /// <summary>把版本号写成当前版本。必须在建表和补列【都】做完之后执行。</summary>
    public static readonly string SetVersionSql = $"PRAGMA user_version = {Version};";
}

/// <summary>
/// 一条「给老表补一列」的升级步骤。
/// </summary>
/// <param name="Table">表名。只会是代码里写死的字面量，不含用户输入。</param>
/// <param name="Column">列名。同上。</param>
/// <param name="Sql">补列语句。</param>
internal sealed record ColumnAddition(string Table, string Column, string Sql);
```


---

## 2. `src/WENSoundCleaner.Core/Platform/FileAssetMapStore.cs`

- 行数：426 ／ sha256(前12)：`c0422645169b`
- 作用：映射仓储：GetOrCreateAssetId / 绑定 platform_asset_id（S1-4、S1-5 主战场）

```csharp
using System.Diagnostics;
using WENSoundCleaner.Core.Database;
using WEN.Audio.Contracts;

namespace WENSoundCleaner.Core.Platform;

/// <summary>
/// 身份映射的读写与批量建立。
///
/// ============================================================
/// 【这一层解决的核心问题】
/// ============================================================
/// Cleaner 原来的身份是 <c>(LibraryId, FullPath)</c> 联合唯一 + <c>Files.Id</c> 自增。
/// 这个身份有两个问题：
///   1. 它绑在【路径】上 —— 而路径会变（移动、重命名、换盘），身份不该跟着变；
///   2. <c>Files.Id</c> 取决于插入顺序 —— 删库重建后同一个文件的 Id 会变。
/// Platform 的宪法第一条要求「资产身份不可丢失」，所以必须另建一套稳定身份。
///
/// 做法：<c>FileAssetMap</c> 表把 <c>Files.Id</c> 映射到一个 UUIDv7。
/// 这个 UUIDv7 一次生成、永不改写；文件怎么移动都不影响它。
///
/// ============================================================
/// 【幂等与可中断】
/// ============================================================
/// 53.7 万行的批量建立可能中途被打断（关机、取消）。所以：
///   · 读是「按主键顺序推进」，不依赖任何游标文件；
///   · 写是 <c>INSERT OR IGNORE</c>，已存在的映射绝不覆盖；
///   · 于是「重跑一遍」永远安全，最多是白跑一些已完成的批次。
/// </summary>
public sealed class FileAssetMapStore
{
    /// <summary>默认批次大小（施工单建议 5000 行/批）。</summary>
    public const int DefaultBatchSize = 5000;

    private readonly DatabaseService _database;

    public FileAssetMapStore(DatabaseService database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <summary>已建立映射的文件记录数。</summary>
    public long CountMappings() => _database.CountAssetMappings();

    /// <summary>取某个文件的 Platform AssetId；没有映射时返回 null。</summary>
    public string? TryGetAssetId(long fileId) => _database.TryGetAssetId(fileId);

    /// <summary>按 Platform AssetId 反查 Cleaner 文件记录 Id。</summary>
    public long? TryGetFileId(string assetId) => _database.TryGetFileIdByAssetId(assetId);

    /// <summary>
    /// 取一个文件的 Asset ID；没有就【现在建一个】。
    ///
    /// ⚠️ 并发下两个线程可能同时为同一个 file_id 生成 ID。
    ///    最终只会有一个写进去（file_id 是主键），另一个被 OR IGNORE 丢掉。
    ///    所以这里插入后【再读一次】，返回数据库里真正生效的那个 ——
    ///    否则调用方可能拿着一个从未落库的 ID 去发事件，Platform 那边查无此资产。
    /// </summary>
    public string GetOrCreateAssetId(long fileId, string? fileHash)
    {
        var existing = _database.TryGetAssetId(fileId);
        if (existing is not null)
        {
            return existing;
        }

        var candidate = AssetIdentity.NewAssetId();
        _database.InsertAssetMapping(fileId, candidate, AssetIdentity.ToContentId(fileHash));

        return _database.TryGetAssetId(fileId) ?? candidate;
    }

    /// <summary>
    /// 给所有还没有映射的 Files 记录建立映射。
    ///
    /// ⚠️ 用 <see cref="DatabaseService.BeginBatch"/> 每批一个事务：
    ///    5000 行一个事务 vs 5000 个事务，在 SQLite 上差几十倍。
    ///
    /// ⚠️ 全程只写 FileAssetMap 一张表。Files 的行数、哈希、路径
    ///    在这之后必须【一个字节都没变】—— 这是 Stage 2 的硬验收项。
    /// </summary>
    public AssetMapBackfillResult BackfillMappings(
        int batchSize = DefaultBatchSize,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var stopwatch = Stopwatch.StartNew();

        var maxFileId = _database.GetMaxFileId();
        var scanned = 0;
        var newlyMapped = 0;
        var alreadyMapped = 0;
        var cursor = 0L;

        while (cursor < maxFileId)
        {
            ct.ThrowIfCancellationRequested();

            var rows = _database.GetFilesForAssetMapping(cursor, batchSize);
            if (rows.Count == 0)
            {
                break;
            }

            using (_database.BeginBatch())
            {
                foreach (var (fileId, fileHash) in rows)
                {
                    var inserted = _database.InsertAssetMapping(
                        fileId,
                        AssetIdentity.NewAssetId(),
                        AssetIdentity.ToContentId(fileHash));

                    if (inserted)
                    {
                        newlyMapped++;
                    }
                    else
                    {
                        alreadyMapped++;
                    }
                }
            }

            cursor = rows[^1].FileId;
            scanned += rows.Count;
            progress?.Report(scanned);
        }

        stopwatch.Stop();

        return new AssetMapBackfillResult(
            ScannedFiles: scanned,
            NewlyMapped: newlyMapped,
            AlreadyMapped: alreadyMapped,
            Elapsed: stopwatch.Elapsed);
    }

    /// <summary>
    /// 补齐映射：只处理【还没有身份】的记录。
    ///
    /// ============================================================
    /// 【它和 BackfillMappings 是两件事，不能互相替代】
    /// ============================================================
    /// <see cref="BackfillMappings"/> 是「一次性迁移」：它把每一行都读一遍，
    /// 靠 INSERT OR IGNORE 丢掉已有的。第一次全量建立时这样最省事。
    ///
    /// 本方法是「日常补齐」：扫描结束、启动维护都会调用它，所以它【必须便宜】——
    /// 只读确实没有身份的那些行（判据走 FileAssetMap 主键，不重算全表连接）。
    /// 库里的身份已经全量覆盖时，它的代价是「按主键顺序扫一遍 Files + 每行一次索引探测」，
    /// 在 53.7 万行上约零点几秒，且不写任何一行。
    ///
    /// ⚠️ 幂等：重跑任意多次，结果完全相同。身份一个都不会被改写。
    /// </summary>
    /// <param name="libraryId">只补这个库；null = 全部库。</param>
    /// <param name="batchSize">每批多少行（一个事务）。</param>
    /// <param name="progress">进度回调（累计处理行数）。</param>
    public AssetMapBackfillResult EnsureMappings(
        long? libraryId = null,
        int batchSize = DefaultBatchSize,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var stopwatch = Stopwatch.StartNew();
        var scanned = 0;
        var newlyMapped = 0;
        var cursor = 0L;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var rows = _database.GetFilesMissingAssetMapping(libraryId, cursor, batchSize);
            if (rows.Count == 0)
            {
                break;
            }

            using (_database.BeginBatch())
            {
                foreach (var (fileId, fileHash) in rows)
                {
                    if (_database.InsertAssetMapping(
                            fileId,
                            AssetIdentity.NewAssetId(),
                            AssetIdentity.ToContentId(fileHash)))
                    {
                        newlyMapped++;
                    }
                }
            }

            cursor = rows[^1].FileId;
            scanned += rows.Count;
            progress?.Report(scanned);
        }

        stopwatch.Stop();

        return new AssetMapBackfillResult(
            ScannedFiles: scanned,
            NewlyMapped: newlyMapped,
            AlreadyMapped: scanned - newlyMapped,
            Elapsed: stopwatch.Elapsed);
    }

    /// <summary>
    /// 保证某条文件记录有身份，返回它。已经有映射时【原样返回】，一个字段都不改。
    ///
    /// 返回 null 只有一种情况：这条 Files 记录不存在。
    ///
    /// ⚠️ 它刻意【不】使用调用方给的哈希（那需要多一个参数，而多数调用点手上
    ///    也没有），而是从 Files 表里读当前的 FileHash —— 内容的真相只有一份。
    /// </summary>
    public string? EnsureMapping(long fileId)
    {
        if (fileId <= 0)
        {
            return null;
        }

        var existing = _database.TryGetAssetId(fileId);
        if (existing is not null)
        {
            return existing;
        }

        var file = _database.GetFileById(fileId);
        if (file is null)
        {
            return null;
        }

        var candidate = AssetIdentity.NewAssetId();
        _database.InsertAssetMapping(fileId, candidate, AssetIdentity.ToContentId(file.FileHash));

        // 并发下另一个线程可能先写进去了 —— 以库里那个为准（同 GetOrCreateAssetId）。
        return _database.TryGetAssetId(fileId) ?? candidate;
    }

    /// <summary>
    /// 哈希算完之后回填内容身份。
    ///
    /// ⚠️ 只更新 content_id，**不碰 asset_id** —— 内容身份变了（比如文件被替换成
    ///    另一段音频）不代表实例身份变了：那仍然「同一个资产位置上的同一份记录」，
    ///    只是内容变了。Platform 用 AssetVersion 表达这件事。
    /// </summary>
    public bool RefreshContentId(long fileId, string? fileHash) =>
        _database.SetAssetContentId(fileId, AssetIdentity.ToContentId(fileHash));

    // ============================================================
    // Platform 资产身份（与 Cleaner 本地身份严格分开）
    // ============================================================
    //
    // ⚠️ 这一组方法与上面那一组【不是同一件事】：
    //   · 上面的 asset_id  = Cleaner 侧稳定身份，本地生成、与 Platform 无关；
    //   · 下面的 platform_asset_id = Platform 真正生成的 AssetId，
    //     只有真的在 Platform 上创建过资产才有值。
    //
    // 为什么必须分开：读 Platform 真实源码确认，CreateAssetAsync 内部
    // 执行 AssetId = AssetId.New()，AssetDraft 里没有 assetId 字段 ——
    // 客户端【无法】指定 Platform 资产 ID。见 DatabaseSchema 里 FileAssetMap
    // 定义处的详细说明。

    /// <summary>取某个文件在 Platform 上的资产 ID；未创建时为 null（正常状态）。</summary>
    public string? TryGetPlatformAssetId(long fileId) => _database.TryGetPlatformAssetId(fileId);

    /// <summary>按 Platform 资产 ID 反查 Cleaner 文件记录 Id。</summary>
    public long? TryGetFileIdByPlatformAssetId(string platformAssetId) =>
        _database.TryGetFileIdByPlatformAssetId(platformAssetId);

    /// <summary>已经在 Platform 上创建过资产的文件记录数。</summary>
    public long CountPlatformAssetMappings() => _database.CountPlatformAssetMappings();

    /// <summary>
    /// 回填 Platform 资产 ID（CreateAsset 成功后调用）。
    ///
    /// ============================================================
    /// 【它必须能「无中生有」】
    /// ============================================================
    /// 上一版这里直接调 <c>DatabaseService</c> 的一条纯 UPDATE，没有映射行时
    /// 静默地更新 0 行 —— 而调用方（<c>PlatformGateway.EnsurePlatformAssetAsync</c>）
    /// 又不看返回值。结果是：Platform 上资产真的建出来了，本地一个字节都没记，
    /// 下一次同一个文件再变一次，又去建一个新资产。身份在两边分裂。
    ///
    /// 现在这一层负责两件事：
    ///   1. 先把本地身份准备好（<see cref="EnsureMapping"/>，没有就建一个）；
    ///   2. 再写 platform_asset_id（不存在的行由 UPSERT 直接建出来）。
    ///
    /// ⚠️ 和 <see cref="EnsureMapping"/> 一样按「先查后写」走：正常路径上
    ///    只多一次 SELECT，绑定的次数本来就极少（只在文件真的要上报变化时）。
    /// </summary>
    /// <returns>
    /// true = 写完之后库里的 platform_asset_id 就是 <paramref name="platformAssetId"/>；
    /// false = 该文件记录不存在 / 它已经绑定了【另一个】Platform 资产（拒绝覆盖）/ 写库失败。
    /// </returns>
    public bool BindPlatformAssetId(long fileId, string platformAssetId) =>
        BindPlatformAssetId(fileId, platformAssetId, replaceExisting: false);

    /// <summary>
    /// 同 <see cref="BindPlatformAssetId(long, string)"/>，但可以选择覆盖已有绑定。
    ///
    /// <paramref name="replaceExisting"/> 只给一种场景用：Platform 侧数据库被重建，
    /// 本地记住的旧 ID 已经彻底失效（那边查无此资产）。这是人工修复动作，
    /// 正常流程【永远】不要传 true —— 覆盖一个仍然有效的绑定 = 把那个资产变成孤儿。
    /// </summary>
    public bool BindPlatformAssetId(long fileId, string platformAssetId, bool replaceExisting)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platformAssetId);

        var normalized = platformAssetId.Trim();

        // 只接受合法 AssetId。存进去一个畸形字符串，之后所有反查都会静默失配，
        // 而那是最难查的一类问题 —— 宁可在写入前当场拒绝。
        if (!AssetIdentity.IsValidAssetId(normalized))
        {
            throw new ArgumentException($"不是合法的 AssetId：{platformAssetId}", nameof(platformAssetId));
        }

        var localAssetId = EnsureMapping(fileId);
        if (localAssetId is null)
        {
            return false;
        }

        return _database.SetPlatformAssetId(fileId, localAssetId, normalized, replaceExisting);
    }

    /// <summary>
    /// 把身份映射从源记录转移到目标记录（文件移动 / 重命名后调用）。
    ///
    /// 见 <see cref="DatabaseService.ReassignAssetMapping"/> 的详细说明：
    /// 目的是让「同一个物理文件搬家之后 Asset ID 不变」。
    /// 目标记录已有映射时返回 false 且【一个字段都不改】—— 绝不覆盖既有身份。
    /// </summary>
    public bool ReassignMapping(long fromFileId, long toFileId) =>
        _database.ReassignAssetMapping(fromFileId, toFileId);
}

/// <summary>批量建立映射的结果。</summary>
/// <param name="ScannedFiles">扫描过的 Files 行数。</param>
/// <param name="NewlyMapped">本次新建立映射的行数。</param>
/// <param name="AlreadyMapped">已有映射、本次跳过的行数。</param>
/// <param name="Elapsed">耗时。</param>
public sealed record AssetMapBackfillResult(
    int ScannedFiles,
    int NewlyMapped,
    int AlreadyMapped,
    TimeSpan Elapsed)
{
    /// <summary>是否所有扫过的行都已经有映射。</summary>
    public bool IsComplete => ScannedFiles == NewlyMapped + AlreadyMapped;
}

/// <summary>
/// Cleaner 文件状态 → Platform 资产状态的翻译。
///
/// ============================================================
/// 【为什么需要一个专门的翻译，而不是直接强转】
/// ============================================================
/// 两边的状态集不是一一对应的：
///
///   Cleaner Status（4 个）        Platform AssetState（9 个）
///   ─────────────────────         ─────────────────────────
///   ACTIVE      （存在且可读） →   Available
///   MISSING     （磁盘上没了） →   Missing
///   UNREADABLE  （在但读不了） →   PendingVerification
///   DELETED     （已删除记录） →   Deleted
///
/// ⚠️ 最容易出错的是 MISSING → OfflineVolume：
///    外置硬盘没插的时候，Cleaner 会把文件标成 MISSING。但那【不是】用户删了文件，
///    只是盘不在。Platform 对这两种情况分得很清楚（Missing vs OfflineVolume），
///    而且明确要求「硬盘未连接不得判 Deleted」。
///    所以判断「盘在不在」是发布方（Cleaner）的责任 —— 见
///    <see cref="IsVolumeOnline"/> 与事件发布层。
/// </summary>
public static class AssetStateMapping
{
    /// <summary>Cleaner 的文件状态常量（与 Files.Status 的 CHECK 约束一致）。</summary>
    public const string Active = "ACTIVE";
    public const string Missing = "MISSING";
    public const string Unreadable = "UNREADABLE";
    public const string Deleted = "DELETED";

    /// <summary>把 Cleaner 的 Status 文本翻译成 Platform 的 <see cref="AssetState"/>。</summary>
    public static AssetState ToPlatformState(string? cleanerStatus) => cleanerStatus switch
    {
        Active => AssetState.Available,
        Missing => AssetState.Missing,
        Unreadable => AssetState.PendingVerification,
        Deleted => AssetState.Deleted,

        // 未知状态：宁可说「待验证」，也不要猜成 Available。
        // 猜错的代价是 Platform 认为一个其实有问题的资产是可用的。
        _ => AssetState.PendingVerification,
    };

    /// <summary>
    /// 判断某个路径所在卷当前是否在线。
    ///
    /// ⚠️ 只在「要上报 MISSING」之前调用。结果是 true 才能报 Missing，
    ///    否则应当报 OfflineVolume —— 见类型注释里的说明。
    /// </summary>
    public static bool IsVolumeOnline(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return !string.IsNullOrEmpty(root) && Directory.Exists(root);
        }
        catch (Exception)
        {
            // 路径本身畸形 —— 当作「无法确认」，由调用方走 OfflineVolume / PendingVerification。
            return false;
        }
    }
}
```


---

## 3. `src/WENSoundCleaner.Core/Platform/PlatformGateway.cs`

- 行数：1164 ／ sha256(前12)：`0bbef5211ac5`
- 作用：接入层核心：CreateAsset(:723) / UpdateAssetLocation(:628) 都在这里（S1-5）

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using WENSoundCleaner.Core.Database;
using WENSoundCleaner.Core.Platform.Tasks;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace WENSoundCleaner.Core.Platform;

/// <summary>
/// <see cref="IPlatformGateway"/> 的实现：封装 Platform SDK 的连接生命周期，
/// 并把 Cleaner 侧发生的事**异步**转成 Platform 调用。
///
/// ============================================================
/// 【设计要点】
/// ============================================================
/// 1. **降级优先**：连接不上不是错误，是常态（用户没装 Platform、Host 没起、
///    正在重启……）。所有失败路径都返回 false 并记日志，绝不抛。
/// 2. **未启用即零动作**：<see cref="PlatformIntegrationOptions.Enabled"/> 为 false 时，
///    连 SDK 的构造函数都不会被调用 —— 不建连接、不起后台任务、不占任何资源。
/// 3. **生命周期串行化**：连接/断开用一把信号量串起来。
/// 4. **发布不阻塞**：<see cref="IPlatformEventSink"/> 的方法只往有界队列里塞一个对象
///    就返回。真正的 JSON-RPC 往返由后台 pump 做 —— 扫描主循环一微秒都不会等它。
///
/// ============================================================
/// ⭐⭐ 【协议覆盖缺口（必须如实记录）】
/// ============================================================
/// 读 Platform 1.0 真实源码后确认，资产域只有 5 个写方法：
///     CreateAsset / UpdateAssetLocation / UpdateMetadata / CreateAssetVersion / PublishAsset
/// 而 <c>AssetHashUpdated</c> / <c>AssetDeleted</c> / <c>AssetRestored</c> /
/// <c>AssetRenamed</c> 这四种事件在 <c>PlatformServices</c> 里【没有任何发送点】。
///
/// 也就是说，施工单第六节要求的这些上报**没有对应的 API 可以表达**：
///     文件删除、文件恢复、文件丢失、磁盘离线、已有资产的哈希更新
///
/// 本实现的处理是：**如实记日志，绝不假装成功**。
/// 不擅自扩展 Platform 冻结协议（施工单第十一节）。
/// 最小兼容方案见 Stage 3 报告。
/// </summary>
public sealed class PlatformGateway : IPlatformGateway
{
    private readonly PlatformIntegrationOptions _options;
    private readonly DatabaseService _database;
    private readonly FileAssetMapStore _assetMap;
    private readonly IPlatformLogger _log;
    private readonly PlatformTaskWiring? _taskWiring;

    /// <summary>
    /// 「等待用户授权」清单（Stage 6-B）。未配置任务接线时为 null。
    ///
    /// ⚠️ 在**构造函数**里就建好（而不是等连上再建）：
    ///    用户完全可能先关掉程序、第二天再打开来处理待授权任务 ——
    ///    那时候还没连上 Platform，但清单必须已经能读出来。
    /// </summary>
    private readonly PlatformAwaitingStore? _awaiting;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>入站事件去重窗口大小（见 <see cref="RememberEvent"/>）。</summary>
    private const int MaxRememberedEventIds = 8192;

    private readonly HashSet<string> _seenEventIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenEventOrder = new();
    private readonly Lock _seenLock = new();

    /// <summary>出站队列。未启用时为 null（连队列都不建）。</summary>
    private readonly Channel<OutboundEvent>? _outbound;

    private PlatformClient? _client;
    private Task? _pumpTask;
    private Task? _supervisorTask;
    private PlatformTaskLoop? _taskLoop;
    private bool _subscriptionStarted;
    private bool _disposed;
    private int _supervisorStarted;

    public PlatformGateway(
        PlatformIntegrationOptions options,
        DatabaseService database,
        IPlatformLogger? logger = null,
        PlatformTaskWiring? taskWiring = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _log = logger ?? NullPlatformLogger.Instance;
        _taskWiring = taskWiring;
        _assetMap = new FileAssetMapStore(database);

        // Stage 6-B：等待用户授权的清单 —— 落盘，且【未连接时也读得出来】。
        if (taskWiring is not null)
        {
            _awaiting = new PlatformAwaitingStore(taskWiring.AwaitingPath);
        }

        if (_options.Enabled)
        {
            _outbound = Channel.CreateBounded<OutboundEvent>(
                new BoundedChannelOptions(Math.Max(_options.OutboundQueueCapacity, 1))
                {
                    // 队列满时【丢弃最新一条】而不是阻塞调用方。
                    // 丢事件的代价是「Platform 少知道一条变化」，
                    // 而阻塞的代价是「用户的扫描卡住」—— 后者不可接受。
                    FullMode = BoundedChannelFullMode.DropWrite,
                    SingleReader = true,
                    SingleWriter = false,
                });
        }
    }

    /// <inheritdoc />
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    /// <inheritdoc />
    public bool IsConnected => State == ConnectionState.Connected && _client?.IsConnected == true;

    /// <inheritdoc />
    public event EventHandler<ConnectionState>? StateChanged;

    // ================================================================
    // 等待用户授权（Stage 6-B，IPlatformTaskCenter）
    // ================================================================

    /// <inheritdoc />
    public IReadOnlyList<PlatformAwaitingTask> AwaitingTasks => _awaiting?.Entries ?? [];

    /// <inheritdoc />
    public event EventHandler? AwaitingTasksChanged;

    private void RaiseAwaitingChanged()
    {
        try
        {
            AwaitingTasksChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log.Warn("待授权清单变化通知的订阅者抛出了异常（已忽略）。", ex);
        }
    }

    /// <inheritdoc />
    public Task<PlatformAuthorizationDecision> ApproveAsync(string taskId, CancellationToken ct = default) =>
        ForwardToTaskLoopAsync(
            taskId,
            (loop, id, token) => loop.ApproveAsync(id, token),
            "当前没有连上 WEN Audio Platform，无法批准任务（清单会保留，稍后可以再试）。",
            ct);

    /// <inheritdoc />
    public Task<PlatformAuthorizationDecision> RejectAsync(string taskId, CancellationToken ct = default) =>
        ForwardToTaskLoopAsync(
            taskId,
            (loop, id, token) => loop.RejectAsync(id, token),
            "当前没有连上 WEN Audio Platform，无法拒绝任务（清单会保留，稍后可以再试）。",
            ct);

    /// <summary>
    /// 把「批准 / 拒绝」转给接单循环 —— 只有它手上有与 Platform 的连接。
    ///
    /// ⚠️ 未连接（<see cref="_taskLoop"/> 为 null）时**明确返回 Unavailable**，
    ///    而不是假装成功：拒绝必须回写 Platform，做不到就要如实说做不到。
    /// </summary>
    private Task<PlatformAuthorizationDecision> ForwardToTaskLoopAsync(
        string taskId,
        Func<PlatformTaskLoop, string, CancellationToken, Task<PlatformAuthorizationDecision>> action,
        string unavailableMessage,
        CancellationToken ct)
    {
        var loop = _taskLoop;

        if (loop is null)
        {
            return Task.FromResult(new PlatformAuthorizationDecision(
                PlatformAuthorizationOutcome.Unavailable, unavailableMessage));
        }

        return action(loop, taskId, ct);
    }

    /// <summary>因为队列满而被丢弃的事件数（可观测性；不影响正确性）。</summary>
    public long DroppedEventCount { get; private set; }

    /// <summary>
    /// 一共尝试过几次连接（含失败的那些）。
    ///
    /// ⭐ 它存在的唯一理由是**可观测性**：「重连到底有没有在跑」这件事
    ///    如果只能靠看日志，就没法被测试直接断言 —— 而「重连没跑」
    ///    恰恰是 R3 的症状（接不上一次就永远不接了）。
    /// </summary>
    public int ConnectAttempts { get; private set; }

    // ================================================================
    // 断线重连（R3）
    // ================================================================

    /// <summary>
    /// 启动「连接监督」后台循环：**接不上就退避重试，掉线了自动接回来**。
    ///
    /// ============================================================
    /// 【R3 是什么】
    /// ============================================================
    /// Stage 6-A 之前，<c>TryConnectAsync</c> 在生产代码里**只被调用一次**：
    /// 启动那一刻接不上（用户还没开 Platform、Host 正在重启、管道还没建好），
    /// 这个进程就**再也不会尝试**了。用户除了重启 Cleaner 没有任何办法。
    /// 掉线之后同样不会自己回来。
    ///
    /// ============================================================
    /// 【为什么是退避而不是固定间隔】
    /// ============================================================
    /// 固定间隔（例如每秒一次）在「Platform 一整天都没开」的情况下会白白
    /// 尝试几万次；而退避到 <see cref="PlatformIntegrationOptions.ReconnectBackoffMaxMs"/>
    /// 封顶之后，最坏情况也只是每 30 秒一次 —— 足够快地恢复，
    /// 又不会变成一台一直在敲门的机器。
    ///
    /// ============================================================
    /// 【它绝不做的事】
    /// ============================================================
    ///   · 未启用时**一个后台任务都不起**（<see cref="PlatformIntegrationOptions.Enabled"/> = false 直接返回）；
    ///   · 不阻塞任何本地功能 —— 它只在自己的后台线程上跑，失败只记日志；
    ///   · 不因为重连失败而改变 Cleaner 的任何行为。
    /// </summary>
    /// <returns>
    /// true = 这一次真的启动了监督循环；
    /// false = 未启用 / 已经启动了 / 网关已释放。
    /// </returns>
    public bool StartConnectSupervisor()
    {
        if (!_options.Enabled || _disposed)
        {
            return false;
        }

        // 幂等：重复调用不会起第二个循环（两个循环会各自重连、互相抢客户端）。
        if (Interlocked.Exchange(ref _supervisorStarted, 1) == 1)
        {
            return false;
        }

        _supervisorTask = Task.Run(() => SuperviseAsync(_shutdown.Token), CancellationToken.None);
        return true;
    }

    /// <summary>
    /// 退避序列的下一步：翻倍，但不超过上限，也不低于起点。
    ///
    /// ⚠️ 单独抽成一个**纯函数**，是为了让它能被确定性地断言 ——
    ///    「退避有没有封顶」这件事如果只能靠计时去猜，测试必然不稳定。
    /// </summary>
    public static TimeSpan NextReconnectDelay(TimeSpan current, TimeSpan initial, TimeSpan max)
    {
        if (max < initial)
        {
            max = initial;
        }

        if (current < initial)
        {
            return initial;
        }

        var doubled = current.TotalMilliseconds * 2;

        return doubled >= max.TotalMilliseconds ? max : TimeSpan.FromMilliseconds(doubled);
    }

    private async Task SuperviseAsync(CancellationToken ct)
    {
        var initial = TimeSpan.FromMilliseconds(Math.Max(_options.ReconnectBackoffMs, 50));
        var max = TimeSpan.FromMilliseconds(
            Math.Max(_options.ReconnectBackoffMaxMs, initial.TotalMilliseconds));

        // 已经连着的时候不空转：隔一段时间确认一次链路还在。
        var healthCheck = max < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : max;

        var delay = initial;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (IsConnected)
                {
                    delay = initial;
                    await Task.Delay(healthCheck, ct).ConfigureAwait(false);
                    continue;
                }

                var connected = await TryConnectAsync(ct).ConfigureAwait(false);

                if (connected)
                {
                    delay = initial;
                    _log.Info("已（重新）接入 WEN Audio Platform。");
                    continue;
                }

                _log.Info(
                    $"暂时接不上 WEN Audio Platform（管道 {_options.PipeName}），"
                    + $"{delay.TotalSeconds:F0} 秒后重试。Cleaner 单机功能不受影响。");

                await Task.Delay(delay, ct).ConfigureAwait(false);
                delay = NextReconnectDelay(delay, initial, max);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // 监督循环自己绝不能死掉 —— 死了就再也没人重连了。
                _log.Warn("接入重连循环出错，稍后继续。", ex);

                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
            }
        }
    }

    // ================================================================
    // 连接
    // ================================================================

    /// <inheritdoc />
    public async Task<bool> TryConnectAsync(CancellationToken ct = default)
    {
        // 未启用：这不是「失败」，是「按配置不接入」。
        // 刻意在创建任何 SDK 对象【之前】返回，保证未启用时零副作用。
        if (!_options.Enabled)
        {
            SetState(ConnectionState.Disconnected);
            return false;
        }

        ConnectAttempts++;

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        var connected = false;
        var isReconnect = false;
        try
        {
            if (_disposed)
            {
                return false;
            }

            if (IsConnected)
            {
                // 已经连上了：订阅与接单循环在【首次连接】时就已经启动过，
                // 这里不必（也不应该）再来一次 —— 重复订阅会重复收事件。
                return true;
            }

            // ============================================================
            // 上一次的客户端还在、但链路已经断了 —— 先释放它。
            // ============================================================
            // ⚠️ 不释放的话，每次重连都会漏掉一个 PlatformClient（它自己
            //    持有管道与后台读线程）。一天重连几百次就是几百个泄漏对象。
            // ⚠️ 同时这也意味着「这是一次重连」：订阅和接单循环都挂在**旧**客户端上，
            //    必须重建 —— 否则重连之后我们会拿着一个已释放的客户端去收发消息，
            //    表现是「连上了，但再也收不到任何事件、也接不了任何任务」。
            var stale = _client;
            if (stale is not null)
            {
                _client = null;
                isReconnect = true;

                await SafeDisposeAsync(stale).ConfigureAwait(false);
            }

            SetState(ConnectionState.Connecting);

            var sdkOptions = new SdkOptions
            {
                PipeName = _options.PipeName,
                ApplicationId = _options.ApplicationId,
                DisplayName = _options.DisplayName,
                Version = AppInfo.Version,
                Kind = PlatformIntegrationOptions.Kind,
                Capabilities = _options.Capabilities,
                HostExecutablePath = _options.HostExecutablePath,
                AutoStartHost = _options.AutoStartHost,
                ClientProtocolVersion = PlatformIntegrationOptions.ProtocolVersion,
                ConnectTimeoutMs = _options.ConnectTimeoutMs,
            };

            var client = new PlatformClient(sdkOptions);

            try
            {
                await client.ConnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SafeDisposeAsync(client).ConfigureAwait(false);

                _log.Warn(
                    $"连接 WEN Audio Platform 失败（管道 {_options.PipeName}），接入功能降级。",
                    ex);

                SetState(ConnectionState.Unavailable);
                return false;
            }

            _client = client;
            SetState(ConnectionState.Connected);

            _log.Info(
                $"已接入 WEN Audio Platform（协议 {client.Platform?.ProtocolVersion}，"
                + $"应用 {_options.ApplicationId}，声明能力 {_options.Capabilities.Count} 项）。");

            // 连接成功后才启动发布循环。
            _pumpTask ??= Task.Run(() => PumpAsync(_shutdown.Token), CancellationToken.None);

            connected = true;
        }
        finally
        {
            _lifecycleGate.Release();
        }

        // ============================================================
        // 订阅与接单在**离开生命周期闸门之后**才启动。
        // ============================================================
        // 两者各自都要做网络往返，把它们压在闸门里会拖慢 DisconnectAsync。
        // 而且两者都【只做锦上添花】的事 —— 失败不影响已经建立的主连接。
        if (connected)
        {
            if (isReconnect)
            {
                // 旧循环拿着的是已经被释放的客户端 —— 必须换成新的。
                await StopTaskLoopAsync().ConfigureAwait(false);

                // 订阅也要重新建（旧订阅挂在旧连接上）。
                _subscriptionStarted = false;
            }

            await StartEventSubscriptionAsync(ct).ConfigureAwait(false);
            await StartTaskLoopAsync(ct).ConfigureAwait(false);
        }

        return connected;
    }

    /// <summary>
    /// 停掉接单循环（重连前必须先停：它握着旧客户端）。
    ///
    /// ⚠️ 待授权清单**不受影响** —— 它属于 <see cref="PlatformAwaitingStore"/>，
    ///    与客户端生命周期无关，新循环会接着用它。
    /// </summary>
    private async Task StopTaskLoopAsync()
    {
        var loop = _taskLoop;
        _taskLoop = null;

        if (loop is null)
        {
            return;
        }

        try
        {
            await loop.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("重连前停止接单循环时出错（已忽略）。", ex);
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var client = _client;
            _client = null;

            if (client is not null)
            {
                await SafeDisposeAsync(client).ConfigureAwait(false);
            }

            SetState(ConnectionState.Disconnected);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        // 主动断开时也要把接单循环停掉并允许重新订阅 ——
        // 否则之后的重连会拿着一份「挂在旧连接上」的循环和订阅标志，
        // 表现是「连上了，但收不到事件、也接不了任务」。
        await StopTaskLoopAsync().ConfigureAwait(false);
        _subscriptionStarted = false;
    }

    // ================================================================
    // 事件发布（入队即返回）
    // ================================================================

    /// <inheritdoc />
    public bool PublishFileDiscovered(long fileId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileDiscovered, fileId, null, null, null, null, null, false));

    /// <inheritdoc />
    public bool PublishHashCompleted(long fileId, string fileHash) =>
        Enqueue(new OutboundEvent(OutboundEventKind.HashCompleted, fileId, null, null, null, fileHash, null, false));

    /// <inheritdoc />
    public bool PublishFileMoved(long fileId, string oldPath, string newPath, string? batchId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileMoved, fileId, oldPath, newPath, batchId, null, null, false));

    /// <inheritdoc />
    public bool PublishFileRenamed(long fileId, string oldPath, string newPath, string? batchId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileRenamed, fileId, oldPath, newPath, batchId, null, null, false));

    /// <inheritdoc />
    public bool PublishFileDeleted(long fileId, string path, string? reason, string? batchId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileDeleted, fileId, path, null, batchId, null, reason, false));

    /// <inheritdoc />
    public bool PublishFileRestored(long fileId, string restoredPath, string? batchId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileRestored, fileId, null, restoredPath, batchId, null, null, false));

    /// <inheritdoc />
    public bool PublishFileMissing(long fileId) =>
        Enqueue(new OutboundEvent(OutboundEventKind.FileMissing, fileId, null, null, null, null, null, false));

    /// <inheritdoc />
    public bool PublishVolumeOffline(string rootPath) =>
        Enqueue(new OutboundEvent(OutboundEventKind.VolumeOffline, 0, rootPath, null, null, null, null, false));

    /// <inheritdoc />
    public bool PublishOperationOutcome(string batchId, bool succeeded, string? detail) =>
        Enqueue(new OutboundEvent(OutboundEventKind.OperationOutcome, 0, null, null, batchId, null, detail, succeeded));

    private bool Enqueue(OutboundEvent item)
    {
        if (_outbound is null || _disposed || !IsConnected)
        {
            return false;
        }

        if (_outbound.Writer.TryWrite(item))
        {
            return true;
        }

        DroppedEventCount++;
        return false;
    }

    // ================================================================
    // 出站 pump
    // ================================================================

    private async Task PumpAsync(CancellationToken ct)
    {
        var reader = _outbound!.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    try
                    {
                        await HandleAsync(item, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        // 单条事件失败不能拖垮整个循环 —— 记日志继续。
                        _log.Warn($"上报事件失败（{item.Kind}，fileId={item.FileId}）。", ex);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭。
        }
        catch (Exception ex)
        {
            _log.Warn("事件发布循环异常退出。", ex);
        }
    }

    private async Task HandleAsync(OutboundEvent item, CancellationToken ct)
    {
        var client = _client;
        if (client is null || !client.IsConnected)
        {
            return;
        }

        switch (item.Kind)
        {
            case OutboundEventKind.FileDiscovered:
                await EnsurePlatformAssetAsync(client, item.FileId, ct).ConfigureAwait(false);
                break;

            case OutboundEventKind.FileMoved:
            case OutboundEventKind.FileRenamed:
            {
                var assetId = await EnsurePlatformAssetAsync(client, item.FileId, ct).ConfigureAwait(false);
                if (assetId is null)
                {
                    break;
                }

                // ⚠️ 移动与重命名在 Platform 侧走【同一个】方法：
                //    UpdateAssetLocation 产生 AssetMoved 事件，Asset ID 不变。
                //    Platform 1.0 没有单独的 Rename 方法（AssetRenamed 事件无发送点）。
                await client.UpdateAssetLocationAsync(
                    assetId.Value, item.NewPath!, item.OldPath, item.BatchId, ct).ConfigureAwait(false);

                _log.Info($"已上报位置变化：{item.OldPath} → {item.NewPath}");
                break;
            }

            case OutboundEventKind.OperationOutcome:
                // 操作结果通过 ReportOperation 上报；这里只在日志留痕。
                _log.Info(
                    $"操作结果：batch={item.BatchId} 成功={item.Succeeded} {item.Detail}");
                break;

            case OutboundEventKind.HashCompleted:
            case OutboundEventKind.FileDeleted:
            case OutboundEventKind.FileRestored:
            case OutboundEventKind.FileMissing:
            case OutboundEventKind.VolumeOffline:
                // ⭐ 协议缺口：Platform 1.0 没有能表达这些变化的写方法。
                //    如实记录，不假装成功（见类型注释里的缺口说明）。
                _log.Info(
                    $"本地已记录但【无法上报 Platform 1.0】（无对应协议方法）："
                    + $"{item.Kind}，fileId={item.FileId}，detail={item.Detail ?? item.NewPath}");
                break;

            default:
                _log.Warn($"未知的出站事件类型：{item.Kind}");
                break;
        }
    }

    /// <summary>
    /// 确保某个 Cleaner 文件在 Platform 上有对应资产，返回它的 AssetId。
    ///
    /// ⚠️ 这是「按需创建」而不是「全量预创建」：
    ///    53.7 万个文件里，绝大多数永远不会变化。为了「有个身份」而先做
    ///    53.7 万次 RPC 是纯粹的浪费；只有真的要上报变化时才创建。
    ///    本地稳定身份（FileAssetMap.asset_id）在 Stage 2 已经全量生成，
    ///    「身份不可丢失」这条要求并不依赖 Platform 在线。
    /// </summary>
    private async Task<AssetId?> EnsurePlatformAssetAsync(
        PlatformClient client, long fileId, CancellationToken ct)
    {
        if (fileId <= 0)
        {
            return null;
        }

        // 已经绑定过 → 直接用。
        var bound = _assetMap.TryGetPlatformAssetId(fileId);
        if (bound is not null && AssetId.TryParse(bound, out var existing))
        {
            return existing;
        }

        var file = _database.GetFileById(fileId);
        if (file is null)
        {
            _log.Warn($"找不到 Files 记录（fileId={fileId}），跳过资产创建。");
            return null;
        }

        var draft = new AssetDraft
        {
            Locations =
            [
                new AssetLocation
                {
                    Path = file.FullPath,
                    VolumeId = SafeVolumeId(file.FullPath),
                    IsPrimary = true,
                    FileSize = file.FileSize,
                    ModifiedTime = new DateTimeOffset(
                        DateTime.SpecifyKind(file.ModifiedTime, DateTimeKind.Local)),
                },
            ],
            ContentHash = file.FileHash,
            HashStatus = file.FileHash is null ? HashStatus.Pending : HashStatus.Computed,
            Metadata = new AssetMetadata
            {
                FileName = file.Filename,
                Extension = file.Extension,
                FileSize = file.FileSize,
            },
            Libraries =
            [
                new LibraryRef
                {
                    LibraryId = AssetIdentity.ToLibraryRefId(file.LibraryId),
                    SourceApplicationId = _options.ApplicationId,
                },
            ],
            InitialState = AssetStateMapping.ToPlatformState(file.Status),
        };

        var asset = await client.CreateAssetAsync(draft, ct).ConfigureAwait(false);

        // ---------- 把 Platform 发的身份记到本地 ----------
        // ⚠️ 这一步【必须】成功，否则刚才那次 CreateAsset 就白做了：
        //    Platform 上多了一个资产，本地却记不住它，下一次同一个文件再变化时
        //    又会去建一个新资产 —— 一个文件在 Platform 上变成好几个资产，
        //    用户看到的是「同一段音频出现了很多条」。
        //
        //    上一版这里调的是一个纯 UPDATE，没有映射行时静默失败、返回值还被忽略。
        //    现在 BindPlatformAssetId 会先把本地身份准备好，再写绑定，并且如实返回成败。
        //    失败只剩两种可能，都值得让用户知道：
        //      · 这条文件记录已经绑定了【另一个】Platform 资产（拒绝覆盖，见 SetPlatformAssetId）；
        //      · 数据库写入失败。
        if (!_assetMap.BindPlatformAssetId(fileId, asset.AssetId.ToString()))
        {
            _log.Warn(
                $"Platform 资产已创建，但本地未能写入绑定：fileId={fileId}，assetId={asset.AssetId}。"
                + "该文件可能已经绑定了另一个 Platform 资产（本地身份与平台身份不一致，需要人工核对）。");
        }
        else
        {
            _log.Info($"已在 Platform 上创建资产：fileId={fileId} → {asset.AssetId}");
        }

        return asset.AssetId;
    }

    private static string? SafeVolumeId(string path)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ================================================================
    // 订阅与任务（Stage 3 订阅 / Stage 4 接单）
    // ================================================================

    /// <summary>
    /// 订阅 Platform 事件流。
    ///
    /// ============================================================
    /// 【SDK 已经把「至少一次」做掉了，本类只负责「幂等」】
    /// ============================================================
    /// <see cref="PlatformClient.SubscribeEventsAsync"/> 内部：
    ///   · 另起一条独立连接，后台读取通知；
    ///   · handler 正常返回后才 <c>AcknowledgeEvent</c>；
    ///   · handler 抛异常则【不 ACK】，重连后按游标重投。
    ///
    /// 也就是说「同一条事件可能被投递多次」是【协议保证】的行为，
    /// 不是异常。所以本类的 handler 必须能对同一条事件重复执行而无副作用 ——
    /// 见 <see cref="HandleInboundEventAsync"/> 里的 <see cref="RememberEvent"/>。
    ///
    /// ============================================================
    /// 【它和主连接是两条连接】
    /// ============================================================
    /// 订阅用的是 SDK 内部的第二条管道，本类的 <see cref="_client"/> 只被用来
    /// 「发起订阅」。因此订阅失败【不影响】已建立的主连接，
    /// 只是「收不到别人的事件」而已 —— 如实记日志，不把状态改成 Disconnected。
    /// </summary>
    /// <inheritdoc />
    public async Task StartEventSubscriptionAsync(CancellationToken ct = default)
    {
        if (!_options.Enabled)
        {
            return;
        }

        var client = _client;
        if (client is null || !client.IsConnected)
        {
            _log.Info("尚未连接 Platform，跳过事件订阅。");
            return;
        }

        if (_subscriptionStarted)
        {
            // 订阅是幂等的：重复调用不建第二条订阅（会重复收事件）。
            _log.Info("事件订阅已经建立，忽略重复请求。");
            return;
        }

        try
        {
            await client.SubscribeEventsAsync(HandleInboundEventAsync, ct).ConfigureAwait(false);
            _subscriptionStarted = true;
            _log.Info("已订阅 Platform 事件流。");
        }
        catch (Exception ex)
        {
            _log.Warn("订阅 Platform 事件流失败，接入功能降级（不影响 Cleaner 单机运行）。", ex);
        }
    }

    /// <summary>
    /// 启动接单循环。
    ///
    /// ============================================================
    /// 【为什么是「懒创建」】
    /// ============================================================
    /// 循环需要 <see cref="PlatformTaskChannel"/>，而通道要一个**已连接**的
    /// <see cref="PlatformClient"/>。客户端只有在 <see cref="TryConnectAsync"/>
    /// 成功之后才存在 —— 所以循环只能在这里、这时才建。
    ///
    /// 幂等：重复调用不会起第二个循环（两个循环会各自接单、互相抢任务）。
    /// </summary>
    /// <inheritdoc />
    public Task StartTaskLoopAsync(CancellationToken ct = default)
    {
        if (!_options.Enabled || _taskWiring is null)
        {
            return Task.CompletedTask;
        }

        var client = _client;
        if (client is null || !client.IsConnected)
        {
            _log.Info("尚未连接 Platform，跳过接单循环启动。");
            return Task.CompletedTask;
        }

        if (_taskLoop is not null)
        {
            _log.Info("接单循环已经启动，忽略重复请求。");
            return Task.CompletedTask;
        }

        try
        {
            var awaiting = _awaiting ?? new PlatformAwaitingStore(_taskWiring.AwaitingPath);

            var loop = new PlatformTaskLoop(
                new PlatformTaskChannel(client),
                new PlatformTaskJournal(_taskWiring.JournalPath),
                awaiting,
                _taskWiring.Authorization,
                _assetMap,
                _taskWiring.HandlerFactory(this),
                _options.ApplicationId,
                _log,
                _taskWiring.PollInterval);

            // 待授权清单的变化要透给界面（「来了一个需要你点头的任务」）。
            loop.AwaitingTasksChanged += (_, _) => RaiseAwaitingChanged();

            loop.Start(ct);
            _taskLoop = loop;

            _log.Info(
                $"接单循环已启动，支持 {loop.SupportedTypes.Count} 类任务："
                + string.Join("、", loop.SupportedTypes));
        }
        catch (Exception ex)
        {
            _log.Warn("启动接单循环失败，接入功能降级（不影响 Cleaner 单机运行）。", ex);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 处理一条入站事件。
    ///
    /// ⚠️ 本方法【绝不能抛】：抛出去 = 不 ACK = 事件被反复重投，
    ///    最后把订阅连接拖垮。所有异常都在这里被吞成一条日志。
    /// </summary>
    private Task HandleInboundEventAsync(EventEnvelope envelope)
    {
        try
        {
            // ---------- 1. 幂等：同一条事件（按 EventId）只处理一次 ----------
            if (!RememberEvent(envelope.EventId))
            {
                return Task.CompletedTask;
            }

            // ---------- 2. 忽略自己发出的事件（LoopGuard 的源头过滤） ----------
            // Platform 会把我们上报的事件（AssetCreated / AssetMoved…）也推回来。
            // 那些是我们自己行为的回声，再处理一次就等于自己响应自己 ——
            // 正是 LoopGuard 要防的循环。第一道防线：根本不处理。
            if (string.Equals(
                    envelope.SourceApplicationId, _options.ApplicationId, StringComparison.OrdinalIgnoreCase))
            {
                _log.Info($"忽略自身事件回环：{envelope.EventType}（seq={envelope.Sequence}）。");
                return Task.CompletedTask;
            }

            switch (envelope.EventType)
            {
                case EventType.TaskCreated:
                    HandleTaskCreated(envelope);
                    break;

                case EventType.TaskCancelled:
                    HandleTaskCancelled(envelope);
                    break;

                default:
                    _log.Info(
                        $"收到 Platform 事件：{envelope.EventType}"
                        + $"（seq={envelope.Sequence}，源={envelope.SourceApplicationId}，"
                        + $"asset={envelope.AssetId}）。");
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"处理 Platform 事件失败（{envelope.EventType}，seq={envelope.Sequence}）。", ex);
        }

        return Task.CompletedTask;
    }

    private void HandleTaskCreated(EventEnvelope envelope)
    {
        TaskCreatedPayload? payload = null;
        try
        {
            payload = envelope.Payload.Deserialize<TaskCreatedPayload>(JsonDefaults.Wire);
        }
        catch (Exception ex)
        {
            _log.Warn($"TaskCreated 载荷解析失败（taskId={envelope.TaskId}）。", ex);
        }

        // 不是派给我们的任务 —— 与我们无关，安静跳过（但已经 ACK 掉，不留积压）。
        if (payload is not null
            && !string.Equals(payload.TargetApplicationId, _options.ApplicationId, StringComparison.OrdinalIgnoreCase))
        {
            _log.Info(
                $"收到派给其它应用的任务：taskId={envelope.TaskId}，目标={payload.TargetApplicationId}，已忽略。");
            return;
        }

        _log.Info(
            $"收到派给本应用的任务：taskId={envelope.TaskId}，类型={payload?.Type}"
            + $"（seq={envelope.Sequence}）。");

        // 把「现在有活了」插队到接单循环的等待前面。
        // ⚠️ 只是【叫醒】它，不在这里做任何任务处理 ——
        //    接单 / 授权 / 执行 / 回报全部只有一条路径（PlatformTaskLoop）。
        _taskLoop?.SignalWork();
    }

    private void HandleTaskCancelled(EventEnvelope envelope)
    {
        if (string.IsNullOrWhiteSpace(envelope.TaskId))
        {
            return;
        }

        _log.Info($"收到任务取消通知：taskId={envelope.TaskId}（seq={envelope.Sequence}）。");
        _taskLoop?.RequestCancel(envelope.TaskId);
    }

    /// <summary>
    /// 记住一条事件的 EventId；返回 false 表示之前已经见过（重复投递）。
    ///
    /// ============================================================
    /// 【为什么是有界的】
    /// ============================================================
    /// 事件流是长期的，把每一个 EventId 都留着会一直涨。这里只保留最近
    /// <see cref="MaxRememberedEventIds"/> 条 —— 而「至少一次 + 按游标重投」
    /// 的重投窗口远小于这个规模，所以有界去重足够用。
    ///
    /// ⚠️ 去重只针对「重复投递」，不针对「同一条业务事实的两条事件」：
    ///    后者 EventId 不同，本来就该各处理各的。
    /// </summary>
    private bool RememberEvent(string eventId)
    {
        if (string.IsNullOrEmpty(eventId))
        {
            return true;
        }

        lock (_seenLock)
        {
            if (!_seenEventIds.Add(eventId))
            {
                return false;
            }

            _seenEventOrder.Enqueue(eventId);
            while (_seenEventOrder.Count > MaxRememberedEventIds)
            {
                _seenEventIds.Remove(_seenEventOrder.Dequeue());
            }

            return true;
        }
    }

    // ================================================================
    // 释放
    // ================================================================

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            try
            {
                await _shutdown.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 取消本身不该抛；真抛了也不影响后续释放。
            }

            var client = _client;
            _client = null;

            if (client is not null)
            {
                await SafeDisposeAsync(client).ConfigureAwait(false);
            }

            SetState(ConnectionState.Disconnected);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        // 先停接单循环：它会调 Platform，必须在客户端被释放之前退出。
        var taskLoop = _taskLoop;
        _taskLoop = null;
        if (taskLoop is not null)
        {
            try
            {
                await taskLoop.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warn("释放接单循环时发生异常（已忽略）。", ex);
            }
        }

        // 等 pump 退出，避免进程退出时还在写日志/用已释放的客户端。
        var pump = _pumpTask;
        if (pump is not null)
        {
            try
            {
                await pump.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 超时或已取消 —— 都不阻塞关闭。
            }
        }

        // 重连监督循环同样要等它退出：它还在后台反复建连接的话，
        // 进程会在「已经认为关完了」之后继续往外敲门。
        // ⚠️ 它平时停在 Task.Delay 上，而 _shutdown 已经被取消，所以这里几乎立刻返回。
        var supervisor = _supervisorTask;
        if (supervisor is not null)
        {
            try
            {
                await supervisor.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 超时或已取消 —— 都不阻塞关闭。
            }
        }

        _shutdown.Dispose();
        _lifecycleGate.Dispose();
    }

    private void SetState(ConnectionState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;

        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch (Exception ex)
        {
            _log.Warn("连接状态通知的订阅者抛出了异常（已忽略）。", ex);
        }
    }

    private async Task SafeDisposeAsync(PlatformClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("释放 Platform 客户端时发生异常（已忽略）。", ex);
        }
    }

    /// <summary>出站事件（队列元素）。</summary>
    private sealed record OutboundEvent(
        OutboundEventKind Kind,
        long FileId,
        string? OldPath,
        string? NewPath,
        string? BatchId,
        string? FileHash,
        string? Detail,
        bool Succeeded);

    private enum OutboundEventKind
    {
        FileDiscovered,
        HashCompleted,
        FileMoved,
        FileRenamed,
        FileDeleted,
        FileRestored,
        FileMissing,
        VolumeOffline,
        OperationOutcome,
    }
}
```


---

## 4. `src/WENSoundCleaner.Core/Platform/PlatformIntegrationOptions.cs`

- 行数：138 ／ sha256(前12)：`397174a31dab`
- 作用：身份、能力、开关（Enabled 默认 false）

```csharp
using WEN.Audio.Contracts;

namespace WENSoundCleaner.Core.Platform;

/// <summary>
/// Cleaner 接入 WEN Audio Platform 1.0 的全部配置。
///
/// ============================================================
/// 【这些值从哪来】
/// ============================================================
/// 每一个都对应 Platform 冻结契约里的一个真实类型，不是本项目自己发明的：
///   · <see cref="ApplicationId"/> / <see cref="DisplayName"/> / <see cref="ApplicationKind"/>
///     → <c>ApplicationRegistration</c>（RegisterApplication 的参数）
///   · <see cref="ProtocolVersion"/> / <see cref="PipeName"/>
///     → <c>SdkOptions</c> 与 <c>CheckCompatibility</c>
///   · <see cref="DeclaredCapabilities"/>
///     → <c>Capability</c> 枚举 + <c>AuthorizationService.Requirements</c>
///
/// ============================================================
/// 【默认关闭】
/// ============================================================
/// <see cref="Enabled"/> 默认为 false。这是刻意的：
///   · Cleaner 首先是「能独立运行的专业工具」，接入 Platform 是附加能力；
///   · 关闭时 <see cref="PlatformGateway"/> 一个字节的网络/管道动作都不会做，
///     Cleaner 的行为与 V1.0.0 完全一致。
/// </summary>
public sealed record PlatformIntegrationOptions
{
    /// <summary>
    /// 稳定应用 ID。
    ///
    /// ⚠️ 这个字符串是 Cleaner 在 Platform 上的【身份】，一旦注册就不要再改：
    ///    任务派发（<c>targetApplicationId</c>）、事件来源（<c>sourceApplicationId</c>）、
    ///    幂等键都基于它。改名 = 在 Platform 眼里变成一个新应用。
    /// </summary>
    public const string DefaultApplicationId = "wen.sound-cleaner";

    /// <summary>展示名（仅供 Platform 侧 UI 与日志显示）。</summary>
    public const string DefaultDisplayName = "WEN Sound Cleaner";

    /// <summary>
    /// 协议管道名。
    ///
    /// 取自 Platform 的 <c>SdkOptions.PipeName</c> 默认值，两者必须一致 ——
    /// 不一致的后果是「连接超时」，而且不会给出任何有用的错误信息。
    /// </summary>
    public const string DefaultPipeName = @"WEN.Audio.Platform.v1";

    /// <summary>
    /// 客户端协议版本（<c>CheckCompatibility</c> 用）。
    ///
    /// Platform 的兼容规则：主版本相同 且 客户端 ≥ 服务端 <c>minClientProtocolVersion</c>。
    /// 1.0 对 1.0 服务端是兼容的。
    /// </summary>
    public const string ProtocolVersion = "1.0";

    /// <summary>是否启用接入。默认 false（灰度开关）。</summary>
    public bool Enabled { get; init; }

    /// <summary>应用 ID。</summary>
    public string ApplicationId { get; init; } = DefaultApplicationId;

    /// <summary>展示名。</summary>
    public string DisplayName { get; init; } = DefaultDisplayName;

    /// <summary>管道名。</summary>
    public string PipeName { get; init; } = DefaultPipeName;

    /// <summary>连接超时（毫秒）。</summary>
    public int ConnectTimeoutMs { get; init; } = 3000;

    /// <summary>断线后重连的基础退避（毫秒）；实际退避按 2 的幂增长并封顶。</summary>
    public int ReconnectBackoffMs { get; init; } = 1000;

    /// <summary>重连退避上限（毫秒）。</summary>
    public int ReconnectBackoffMaxMs { get; init; } = 30_000;

    /// <summary>任务轮询间隔（毫秒）。Platform 推荐「轮询 + 事件」双通道。</summary>
    public int TaskPollIntervalMs { get; init; } = 5000;

    /// <summary>待发布事件的本地队列容量。满了就丢弃（Platform 侧可游标补拉）。</summary>
    public int OutboundQueueCapacity { get; init; } = 4096;

    /// <summary>声明的能力。见 <see cref="DeclaredCapabilities"/>。</summary>
    public IReadOnlyList<Capability> Capabilities { get; init; } = DeclaredCapabilities;

    /// <summary>Host 可执行文件路径（可选，用于自动拉起；默认不拉起）。</summary>
    public string? HostExecutablePath { get; init; }

    /// <summary>是否允许自动拉起 Host。默认 false —— Cleaner 不替用户决定要不要起一个后台服务。</summary>
    public bool AutoStartHost { get; init; }

    /// <summary>一个「完全不接入」的默认配置。</summary>
    public static PlatformIntegrationOptions Disabled { get; } = new();

    /// <summary>
    /// Cleaner 声明给 Platform 的能力集合。
    ///
    /// ============================================================
    /// 【为什么是这几个】
    /// ============================================================
    /// 依据是 <c>AuthorizationService.Requirements</c>（Platform 侧真实映射表），
    /// 以及 Cleaner 真实具备的功能（不是「希望具备」）：
    ///
    ///   Scan          —— 扫描音频库（AudioScanService）
    ///   Hash          —— 计算 SHA-256 内容指纹（AudioHashService）
    ///   Move          —— 移动文件（FileMoveService）
    ///   Rename        —— 重命名（UpdateAssetLocation 的授权之一）
    ///   Organize      —— 整理；同时也是 ReportOperation 报告 Delete 类操作时的授权
    ///   Restore       —— 从回收站恢复（RestoreService）
    ///   AssetManagement —— 创建/更新资产与版本（Cleaner 是资产的产生者）
    ///   Search        —— 查询资产（用于对账）
    ///
    /// ============================================================
    /// 【关于 Delete】
    /// ============================================================
    /// Platform 的 <c>Capability</c> 枚举里【没有】Delete，而 Cleaner 确实会
    /// 把文件送进回收站。这不构成协议缺口：<c>ReportOperation</c> 的授权列表是
    ///   [Organize, AssetManagement, Scan, Hash, Move, Rename, Restore]
    /// 且判定语义是 <c>allowed.Any(...)</c>（满足任意一个即可），
    /// 所以声明 Organize 就足以报告 Delete 类型的操作。
    /// ⇒ 不需要任何协议扩展。此观察已登记在 Stage 1 决策记录。
    /// </summary>
    public static IReadOnlyList<Capability> DeclaredCapabilities { get; } =
    [
        Capability.Scan,
        Capability.Hash,
        Capability.Move,
        Capability.Rename,
        Capability.Organize,
        Capability.Restore,
        Capability.AssetManagement,
        Capability.Search,
    ];

    /// <summary>Cleaner 在 Platform 上的应用种类。</summary>
    public const ApplicationKind Kind = ApplicationKind.SoundCleaner;
}
```


---

## 5. `src/WENSoundCleaner.Core/Platform/AssetIdentity.cs`

- 行数：97 ／ sha256(前12)：`75287bab7e8b`
- 作用：本地稳定 asset_id 的生成与校验

```csharp
using WEN.Audio.Contracts;

namespace WENSoundCleaner.Core.Platform;

/// <summary>
/// 身份翻译工具：把 Cleaner 的身份概念翻译成 Platform 的身份概念。
///
/// ============================================================
/// 【必须严格区分的四种身份】
/// ============================================================
///   · <b>Cleaner File ID</b>  = <c>Files.Id</c>（自增主键，随会话/重建可能变化）
///   · <b>Platform Asset ID</b> = UUIDv7（路径无关、一次生成永不改写）
///   · <b>Content ID</b>       = <c>sha256:&lt;hex&gt;</c>（【内容】身份，与实例无关）
///   · <b>Location</b>         = <c>Files.FullPath</c>（位置，**不是身份**）
///
/// ⚠️ 最容易犯的错误是「用 Content ID 当 Asset ID」。两者语义完全不同：
///    两份内容【完全一样】的音频文件 —— 例如同一个音效在库里存了两份 ——
///    Content ID 相同，但它们必须是【两个不同的资产】，各自有自己的 Asset ID。
///    Platform 的 <c>RelationshipKind.DuplicateOf</c> 就是用来表达这种关系的。
/// </summary>
public static class AssetIdentity
{
    /// <summary>
    /// 生成一个 Cleaner 侧的稳定资产身份（UUIDv7）。
    ///
    /// ⚠️ 这【不是】Platform 的 AssetId。两者的区别见
    ///    <see cref="FileAssetMapStore"/> 与 DatabaseSchema 里 FileAssetMap 的说明：
    ///      · 本方法生成的 → 存在 FileAssetMap.asset_id，本地生成、与 Platform 无关；
    ///      · Platform 生成的 → 存在 FileAssetMap.platform_asset_id，CreateAsset 之后才有。
    ///
    /// 用 Platform 契约自带的 <see cref="AssetId.New"/>（UUIDv7）而不是自己拼 GUID：
    /// 复用同一套 ID 格式，让两边「看起来一样、语义不同」的两个 ID 至少
    /// 在格式与校验上是统一的（同一套 TryParse 能同时校验它们）。
    /// 返回 canonical 字符串形式（无前缀），与两个列的存储格式一致。
    /// </summary>
    public static string NewAssetId() => AssetId.New().ToString();

    /// <summary>
    /// 判断一个字符串是不是合法的 AssetId。
    /// 接受带 <c>asset:</c> 前缀与不带的两种写法（Platform 的 TryParse 语义）。
    /// </summary>
    public static bool IsValidAssetId(string? value) => AssetId.TryParse(value, out _);

    /// <summary>
    /// 把 Cleaner 的 <c>Files.FileHash</c> 翻译成 Platform 的 Content ID 规范串。
    ///
    /// 输入：SHA-256 的 64 位十六进制（大小写均可，Cleaner 存的是小写）。
    /// 输出：<c>sha256:&lt;64位小写hex&gt;</c>；无法识别时返回 null。
    ///
    /// ⚠️ 返回 null 表示「内容身份尚未建立」，对应 Platform 的
    ///    <c>HashStatus.Pending</c> —— 与 Cleaner 的「哈希可空、可增量补算」
    ///    机制天然对齐（<c>CountFilesNeedingHash</c> / <c>SetFileHash</c>）。
    ///
    /// ⚠️ 这里【不抛异常】。Cleaner 的 FileHash 来自用户磁盘上的历史数据，
    ///    遇到一条脏数据不应该让整批对账中断 —— 返回 null 让它走 Pending 分支。
    /// </summary>
    public static string? ToContentId(string? fileHash)
    {
        if (string.IsNullOrWhiteSpace(fileHash))
        {
            return null;
        }

        var hash = fileHash.Trim().ToLowerInvariant();

        if (hash.Length != 64)
        {
            return null;
        }

        foreach (var c in hash)
        {
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex)
            {
                return null;
            }
        }

        // 到这里格式已确认合法，FromHash 不会再抛。
        return ContentId.FromHash(hash).ToPrefixedString();
    }

    /// <summary>
    /// 判断一个字符串是不是合法的 Content ID（<c>sha256:&lt;hex&gt;</c>）。
    /// </summary>
    public static bool IsValidContentId(string? value) => ContentId.TryParse(value, out _);

    /// <summary>
    /// 把 Cleaner 的 <c>Libraries.Id</c> 翻译成 Platform 的库引用 ID。
    ///
    /// 用 <c>cleaner-lib-{Id}</c> 这种带来源前缀的形式，而不是裸数字：
    /// Platform 上可能同时存在多个应用的库引用，裸数字会撞车
    /// （Cleaner 的「库 1」和 Library 的「库 1」是两回事）。
    /// </summary>
    public static string ToLibraryRefId(long libraryId) => $"cleaner-lib-{libraryId}";
}
```


---

## 6. `src/WENSoundCleaner.Core/Platform/AssetIdentityMaintenance.cs`

- 行数：52 ／ sha256(前12)：`175f19cc04f4`
- 作用：启动时的身份维护入口

```csharp
using WENSoundCleaner.Core.Jobs;

namespace WENSoundCleaner.Core.Platform;

/// <summary>
/// 身份映射的日常维护：把「还没有身份」的记录补齐。
///
/// ============================================================
/// 【为什么单独抽成一个类，而不是写在 App 里三行搞定】
/// ============================================================
/// 这段逻辑有两个必须成立的性质，而它们都【不能靠肉眼 review 保证】：
///   1. 它和扫描 / 哈希 / 移动互斥（同一时刻只允许一个任务大范围写库）；
///   2. 拿不到闸门时【立刻放弃】，绝不排队等 —— 否则用户关程序时会被它拖住。
///
/// 如果这两条直接写在 <c>App.StartAssetIdentityEnsure</c> 里，它们就永远
/// 只能靠人读代码来确认：<c>App</c> 一被实例化就会去碰真实数据目录，
/// 测试根本没法构造它（这是本项目的一条铁律）。
///
/// 抽出来之后，这段逻辑变成了一个可以用临时数据库直接断言的东西：
/// 「闸门被占 ⇒ 一行都不写」「闸门空闲 ⇒ 补齐并且可以重跑」。
/// </summary>
public static class AssetIdentityMaintenance
{
    /// <summary>
    /// 尝试补齐全部身份映射。
    ///
    /// ⚠️ 拿不到操作闸门时返回 null 而【不抛异常、不等待】：
    ///    那说明正好有扫描 / 哈希在跑 —— 扫描结束时会自己补齐（见
    ///    <c>AudioScanService</c> 收尾），别的任务跑完之后下次启动再补。
    ///    在这里排队等一个几分钟的扫描，只会让「关不掉程序」。
    /// </summary>
    /// <param name="store">身份映射存储。</param>
    /// <param name="gate">操作闸门（必须与扫描 / 移动共用同一个实例）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>补齐结果；闸门被别的任务占着时返回 null。</returns>
    public static AssetMapBackfillResult? TryRun(
        FileAssetMapStore store,
        OperationGate gate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(gate);

        using var lease = gate.TryEnter(OperationGate.ScopeAssetIdentity);
        if (lease is null)
        {
            return null;
        }

        return store.EnsureMappings(ct: ct);
    }
}
```


---

## 7. `src/WENSoundCleaner.App/Services/AppServices.cs`

- 行数：571 ／ sha256(前12)：`a630b5d16e8a`
- 作用：生产装配：网关与仓储怎么接起来的（S2-7 真 Host 联调会用到）

```csharp
using WENSoundCleaner.Core;
using WENSoundCleaner.Core.Cleanup;
using WENSoundCleaner.Core.Database;
using WENSoundCleaner.Core.Directories;
using WENSoundCleaner.Core.Duplicates;
using WENSoundCleaner.Core.Files;
using WENSoundCleaner.Core.Hashing;
using WENSoundCleaner.Core.Jobs;
using WENSoundCleaner.Core.Libraries;
using WENSoundCleaner.Core.Merge;
using WENSoundCleaner.Core.Metadata;
using WENSoundCleaner.Core.Packages;
using WENSoundCleaner.Core.Platform;
using WENSoundCleaner.Core.Platform.Tasks;
using WENSoundCleaner.Core.Query;
using WENSoundCleaner.Core.Restore;
using WENSoundCleaner.Core.Scanner;
using WENSoundCleaner.Core.Snapshot;
using WENSoundCleaner.Core.Workflows;

namespace WENSoundCleaner.App.Services;

/// <summary>
/// 应用的服务组合根（composition root）。
///
/// 全程序【只有这一个地方】知道「谁依赖谁、用哪个实现」。
/// 界面（MainWindow / MainViewModel）拿到的是接口，不知道底下是 SQLite、也不知道扫描怎么实现。
///
/// 这样做的意义：
///   · 以后要换界面，只要还从这里取服务，Core 一行都不用改；
///   · 测试时可以把任意一个服务替换成假的实现，不需要真的去扫磁盘。
/// </summary>
public sealed class AppServices
{
    private AppServices(
        AppPaths paths,
        DatabaseService database,
        IRecycleBinService recycleBin,
        IDirectoryRecycleBinService directoryRecycleBin,
        IRecycleBinLocator recycleBinLocator,
        PlatformIntegrationOptions? platformOptions)
    {
        Paths = paths;
        Database = database;

        // 任务进度快照（托盘 / 进度保护功能：关闭窗口不丢进度）。
        // 界面偏好设置和它放在一起 —— 两者都是「和数据目录同生共死的小文件」。
        Checkpoints = new JobCheckpointStore(paths.JobCheckpointFile);
        UiSettings = new UiSettingsStore(paths.UiSettingsFile);

        // Platform 接入的【用户配置】（默认关闭）。
        // ⚠️ 这里只是把「读/写那份 JSON」的能力准备好 —— 它本身不建任何 SDK 对象、
        //    不碰任何管道。要不要真的接入由构造参数 platformOptions 决定（见下）。
        PlatformSettings = new PlatformSettingsStore(paths.PlatformSettingsFile);

        // 音频库状态快照 + 启动变动检测（阶段 6）。
        // ⚠️ 它只【读】磁盘顶层条目名来做比较 —— 不扫描、不动文件、不改数据库。
        //    写快照只在「整库扫描完整确认」「正常退出」两个任务级时点发生。
        LibraryState = new LibraryStateStore(paths.LibraryStateFile);
        Changes = new LibraryChangeDetector();

        // ---------- 操作闸门（V1.6 Step 2 §十八；R1 扩大到全部会动文件/写库的操作） ----------
        // ⚠️ 全程序【只有一个】闸门实例，而且是【先造它、再拿它去建服务】。
        // 扫描 / 移动 / Hash / 清理 / 合并 / 补读 / 空文件夹清理必须抢同一把锁；
        // 各造一个等于完全没有保护，而且不会有任何报错 ——
        // 只是偶尔出现「我明明搬成功了，程序说文件丢了」。
        Operations = new OperationGate();

        // ---------- Platform 接入（可选，默认关闭） ----------
        // ⚠️ 默认 PlatformIntegrationOptions 是 Enabled = false，所以这一整段
        //    在「没接入」时【一个 SDK 对象都不创建】—— 单机运行与 V1.0.0 逐字节一致。
        //    启用时才会建网关，并把「事件出口」换成真实网关。
        //
        // ⚠️ 这里【只创建对象，不连接】：连接是 App 启动流程后面才做的事。
        //    这样「构造组合根」这一步永远不会因为 Platform 没装而变慢或失败。
        IPlatformEventSink events = NullPlatformEventSink.Instance;

        // 移动工作流的「占位引用」。
        // ⚠️ 它存在的唯一原因是【顺序】：网关必须先于扫描 / 移动服务存在
        //    （那些服务要拿它当事件出口），而处理器又需要工作流。
        //    用这个局部变量把「真正构造处理器」推迟到 StartTaskLoopAsync 那一刻，
        //    那时下面的 Workflow 已经赋值完成。
        //    万一真的在赋值前被调用，RequireWorkflow 会抛出**说清楚原因**的异常，
        //    而不是一个 NRE。
        FileMoveWorkflow? workflowForTasks = null;

        if (platformOptions is { Enabled: true })
        {
            Platform = new PlatformGateway(
                platformOptions,
                database,
                logger: null,
                new PlatformTaskWiring(
                    paths.PlatformTaskJournalFile,

                    // Stage 6-B：等待用户授权的清单。⚠️ 必须落盘 ——
                    // Platform 的 ListPendingTasks 看不到 WaitingForUser 的任务，
                    // 清单丢了它们就永远没人能处理。
                    paths.PlatformAwaitingFile,

                    // ⚠️ 默认：**拒绝**破坏性任务（移动 / 重命名 / 删除 / 恢复）。
                    //    它们会被推进 WaitingForUser，而不是被执行 ——
                    //    这是 Cleaner「绝不替用户动文件」这条铁律在接入层的落点。
                    //    用户可以在界面上逐个批准（Stage 6-C）。
                    new PlatformTaskAuthorization(),

                    // 处理器**惰性**构造：这个委托要到 StartTaskLoopAsync 那一刻才被调用。
                    eventSink =>
                    [
                        new HashAssetTaskHandler(database, eventSink),
                        new FileMoveTaskHandler(database, RequireWorkflow(workflowForTasks), renames: false),
                        new FileMoveTaskHandler(database, RequireWorkflow(workflowForTasks), renames: true),
                    ]));

            events = Platform;
        }

        Libraries = new LibraryService(database);
        Scanner = new AudioScanService(database, Checkpoints, Operations, events);
        Hasher = new AudioHashService(database, Operations, events);
        Files = new FileQueryService(database);

        // ---------- 文件记录的稳定身份（FileAssetMap） ----------
        // ⚠️ 它【不是】Platform 接入的附属品，所以【无条件】构造：
        //    「这条记录是谁」是 Cleaner 自己的数据，与「要不要连 Platform」无关。
        //    接入只决定「要不要把身份告诉 Platform」，不决定「要不要有身份」。
        //
        // ⚠️ 这也修掉了一个真实缺陷：以前只有在 Enabled = true 时才会构造它，
        //    而即便构造了也没有任何生产代码去建立映射行 ——
        //    于是 FileAssetMap 在所有机器上都是一张空表。
        AssetIdentities = new FileAssetMapStore(database);

        // 回收站实现是 Windows 专有的，所以留在界面层；
        // Core 只认识 IRecycleBinService / IDirectoryRecycleBinService 这两个接口。
        RecycleBin = recycleBin;
        DirectoryRecycleBin = directoryRecycleBin;
        Cleanup = new CleanupService(database, recycleBin, Operations, events);

        // 撤销（Stage 8）：定位器也是「知道 Windows 回收站长什么样」的东西，
        // 同样只把接口留给 Core。
        Restore = new RestoreService(database, new RecycleBinParser(), recycleBinLocator, new RestoreFileMover(), events);

        // 音效包（Stage 9）：包清单完全从 Files 表派生，没有新表、没有第二套目录索引。
        Packages = new PackageService(database);
        PackageCleanup = new PackageCleanupService(database, recycleBin, directoryRecycleBin);

        // 「音效包重复清理」（Stage 9.1）：把【已有的精确重复结果】按父文件夹
        // 聚合成包对。⚠️ 它不扫描磁盘、不重算 Hash —— 只走 SQL。
        // 旧的「A / B 各扫一个文件夹」模型已经删掉了：那种设计等于让用户
        // 先猜「哪两个目录可能重复」，而用户根本不知道自己要找什么。
        PackagePairs = new PackagePairService(database);

        // 空文件夹清理（Stage 9）：和音频扫描 / Hash / 重复判断【完全无关】的独立模块。
        EmptyFolders = new EmptyFolderScanner();
        EmptyFolderCleanup = new EmptyFolderCleanupService(database, directoryRecycleBin, Operations);

        // 合并音效包（Stage 9.2）：把源包里【独有的】文件复制进目标包。
        //
        // ⚠️ 它是纯【音效包级】操作：合并这一层没有「某一个同名文件留哪一份」
        //    这个概念（那是「精确重复」那一层的职责）。所以：
        //   · 同名但内容不同的文件一律【不动】—— 两边都不碰；
        //   · 合并成功后删源包，走的是既有的 IPackageCleanupService（整包回收站），
        //     而且必须「没有内容冲突」才允许删；
        //   · 复制用的是 File.Copy(overwrite: false) —— 目标位置已经有文件时
        //     复制【一定失败】，绝不覆盖。
        //   它因此【不需要】IRecycleBinService：本层从不删单个文件。
        Merge = new MergeService(database, new MergeFileCopier(), PackageCleanup, Operations);

        // 音频 metadata 补读（Stage 9.1）。
        // 它和「扫描」「算 Hash」是三件各管各的事：
        //   扫描 → 有哪些文件；算 Hash → 内容是否重复；补读 → 技术属性（只读文件头）。
        // ⚠️ 53.7 万个文件要跑 1~5 小时，所以【只在用户亲手点按钮时才跑】。
        MetadataBackfill = new AudioMetadataBackfillService(database, Operations);

        // 文件移动（V1.6 Step 2）：把【一个音频文件】从一个路径搬到另一个路径。
        //
        // ⚠️ 它和上面所有服务都不同的一点：它会【真的移动用户的文件】。
        //    所以它的规矩也最严：只搬同一个卷、绝不覆盖、绝不跨库、
        //    只在「文件系统移动成功 + 源/目标验证成功 + 数据库同步成功」
        //    三者齐全时才算成功，而且旧记录只标 MISSING、绝不删除。
        //    它拿到的是【和扫描同一个】闸门 —— 两者绝不能同时跑。
        Move = new FileMoveService(database, new FileSystemFileMover(), Operations);

        // 文件移动的完整链路（V1.6 Step 3）：搬完之后对【源 / 目标那两个父目录】
        // 做一次局部扫描，用「重新读一遍磁盘」来印证移动写下的那两条记录。
        //
        // ⚠️ R1：它【自己】拿走闸门，而且一拿就是整个工作流的生命周期 ——
        //    移动（Move 内部取 ScopeFileMove）和局部扫描（Scanner 内部取 ScopeScan）
        //    都会变成【嵌套获取】，不再有「移动已结束、扫描还没开始」的空窗期。
        //    所以「移动 → 复核扫描」自始至终独占一把锁。
        Workflow = new FileMoveWorkflow(
            Move,
            Scanner,
            Operations,
            events,
            AssetIdentities);

        // 工作流建好了 —— 现在把占位引用补上，任务处理器随时可以被构造。
        workflowForTasks = Workflow;
    }

    /// <summary>
    /// 取工作流；为 null 时抛一个**说清楚原因**的异常（而不是让调用方撞上 NRE）。
    ///
    /// 它只会在「接入已启用、但接单循环早于工作流构造被启动」时触发 ——
    /// 按当前组合根的顺序这不可能发生；留着它是为了万一将来有人调整了顺序，
    /// 能立刻看到原因，而不是拿到一个空引用异常。
    /// </summary>
    private static FileMoveWorkflow RequireWorkflow(FileMoveWorkflow? workflow) =>
        workflow ?? throw new InvalidOperationException(
            "移动工作流尚未构造完成，任务处理器无法建立。"
            + "（组合根里的构造顺序被改动了？网关必须先于服务、工作流必须在接单循环之前建好。）");

    /// <summary>数据目录规划。</summary>
    public AppPaths Paths { get; }

    /// <summary>数据库服务（引擎层，界面一般不直接用）。</summary>
    public DatabaseService Database { get; }

    /// <summary>
    /// 「未完成任务进度」快照的读写。
    ///
    /// 界面用它来判断「上次是不是有任务没做完」，并在退出时把现场保存下来。
    /// 真正的进度保存在数据库里，这个快照只是让程序下次启动时【知道】有这么回事。
    /// </summary>
    public JobCheckpointStore Checkpoints { get; }

    /// <summary>界面偏好设置（例如「关闭窗口的提示不再显示」）。</summary>
    public UiSettingsStore UiSettings { get; }

    /// <summary>
    /// Platform 接入的用户配置（是否接入、管道名）。
    ///
    /// ⚠️ 它默认是「不接入」。用户改了这个文件之后需要【重启程序】才生效 ——
    ///    因为「接入 / 不接入」决定了组合根里要不要构造网关，
    ///    而组合根在进程启动时就定下来了（见 <see cref="CreateDefault()"/>）。
    /// </summary>
    public PlatformSettingsStore PlatformSettings { get; }

    /// <summary>
    /// 「音频库状态快照」的读写（阶段 6）。
    ///
    /// 它在两个时点被写入：一次**完整确认**的整库扫描结束之后、程序正常退出之前。
    /// 读取只在启动时发生一次，用来做轻量变动检测。
    /// </summary>
    public LibraryStateStore LibraryState { get; }

    /// <summary>
    /// 启动时的音效库变动检测（阶段 6）。
    ///
    /// ⚠️ 它**只报告、不行动**：不会自动扫描，更不会碰任何文件。
    /// 检测到变化之后要不要扫、要不要清理，永远由用户决定。
    /// </summary>
    public LibraryChangeDetector Changes { get; }

    /// <summary>音频库管理。</summary>
    public ILibraryService Libraries { get; }

    /// <summary>扫描服务。</summary>
    public IScanService Scanner { get; }

    /// <summary>Hash 计算服务。</summary>
    public IHashService Hasher { get; }

    /// <summary>文件查询服务（分页）。</summary>
    public IFileQueryService Files { get; }

    /// <summary>
    /// 文件记录的稳定身份（<c>FileAssetMap</c>）：谁是谁，与路径无关。
    ///
    /// ⚠️ 它在「未接入 Platform」时同样存在、同样会被写入。
    ///    身份是 Cleaner 自己的资产记录，不是 Platform 的附属品 ——
    ///    没有它，一次搬家就会让 Platform 看到一个资产消失、另一个凭空出现。
    /// </summary>
    public FileAssetMapStore AssetIdentities { get; }

    /// <summary>把文件发送到 Windows 回收站的能力（生产实现）。</summary>
    public IRecycleBinService RecycleBin { get; }

    /// <summary>
    /// 把【目录】发送到 Windows 回收站的能力。
    ///
    /// 和 <see cref="RecycleBin"/> 是同一个类实现的（<c>WindowsRecycleBinService</c>），
    /// 所以「本程序唯一会动用户文件的地方」依然是那一个文件。
    /// </summary>
    public IDirectoryRecycleBinService DirectoryRecycleBin { get; }

    /// <summary>已确认的重复文件清理（发送到回收站）。</summary>
    public ICleanupService Cleanup { get; }

    /// <summary>把回收站里的文件恢复到原处（Stage 8 撤销）。</summary>
    public IRestoreService Restore { get; }

    /// <summary>音效包查询（Stage 9）：包清单从 Files 表派生，没有新表。</summary>
    public IPackageService Packages { get; }

    /// <summary>音效包的【文件夹级】删除（Stage 9）：删的是整个包目录。</summary>
    public IPackageCleanupService PackageCleanup { get; }

    /// <summary>
    /// 「音效包重复清理」的数据来源（Stage 9.1）。
    ///
    /// 它回答两个问题：哪些音效包之间有重复关系、某两个包具体哪些文件重复。
    /// ⚠️ 数据全部来自【精确重复】已经算好的 Hash —— 本服务既不扫磁盘也不重算 Hash。
    /// </summary>
    public IPackagePairService PackagePairs { get; }

    /// <summary>空文件夹扫描（Stage 9）：和音频完全无关的独立模块。</summary>
    public IEmptyFolderScanner EmptyFolders { get; }

    /// <summary>空文件夹清理（Stage 9）：把选中的空目录送进回收站。</summary>
    public IEmptyFolderCleanupService EmptyFolderCleanup { get; }

    /// <summary>
    /// 合并音效包（Stage 9.2）—— 纯【音效包级】操作。
    ///
    /// 它做的事只有一件：把源包里【独有的】文件复制进目标包，然后
    /// （在用户明确要求、逐个核对通过、而且没有内容冲突的前提下）把源包送进回收站。
    /// ⚠️ 绝不覆盖目标位置已有的文件；同名的冲突文件两边都不碰；
    /// 绝不在核对没通过或有冲突时删源包。
    /// </summary>
    public IMergeService Merge { get; }

    /// <summary>
    /// 音频 metadata 补读（Stage 9.1）：给已有文件补上时长 / 采样率 / 位深 / 声道 / 格式 / 比特率。
    ///
    /// ⚠️ 它【不重算 Hash】。真实库实测：只读文件头约 6.5~34 毫秒/文件，
    /// 而读完整文件算 SHA-256 差几个数量级 —— 53.7 万个文件上这就是「一小时」和「一整天」。
    /// </summary>
    public IMetadataBackfillService MetadataBackfill { get; }

    /// <summary>
    /// 操作闸门（V1.6 Step 2 §十八）：同一时刻只允许一个「会动文件 / 会大范围读写数据库」
    /// 的任务在跑。扫描和文件移动共用这一个实例。
    /// </summary>
    public OperationGate Operations { get; }

    /// <summary>
    /// 文件移动（V1.6 Step 2）：把一个音频文件从一个路径搬到另一个路径。
    ///
    /// ⚠️ 它是本程序里【第二个】会动用户文件的东西（第一个是回收站实现）。
    /// 但它搬完之后文件仍然在磁盘上、内容一个字节没变，所以它【不】走回收站，
    /// 也【不】参与撤销 —— 它只在自己的那个库内、同一个卷上、且目标不存在时动手。
    /// </summary>
    public IFileMoveService Move { get; }

    /// <summary>
    /// 一次「安全文件移动」的完整链路（V1.6 Step 3）。
    ///
    /// ============================================================
    /// 【它比 Move 多了什么】
    /// ============================================================
    /// <see cref="Move"/> 只做到「文件到了新位置 + 数据库同步了」。
    /// 本服务在它之后补上第 7 步：对【源父目录 + 目标父目录】做一次局部扫描 ——
    /// 这是唯一一个「重新读一遍磁盘」来印证那两条记录的动作。
    /// 两个父目录之外一个字节都不碰，也绝不触发全库 Hash / 全表聚合。
    ///
    /// ⚠️ 界面应该走这一个，而不是直接走 <see cref="Move"/>：
    ///    少了那一步复核，一次「搬成功了但磁盘上其实不太对」的移动
    ///    在界面上看起来会和一次完全正常的移动一模一样。
    /// </summary>
    public FileMoveWorkflow Workflow { get; }

    /// <summary>
    /// WEN Audio Platform 接入网关。
    ///
    /// ⚠️ 【未启用时为 null】—— 这不是「还没连上」，而是「按配置不接入」。
    ///    默认配置（<see cref="PlatformIntegrationOptions.Enabled"/> = false）下
    ///    它就是 null，界面不应该据此显示任何「连接中 / 断开」之类的状态。
    ///
    /// ⚠️ 即便不为 null，也【只是对象已创建】，连接要等 App 启动流程显式调用
    ///    <see cref="IPlatformGateway.TryConnectAsync"/>。连不上不影响 Cleaner 单机运行。
    /// </summary>
    public IPlatformGateway? Platform { get; }

    /// <summary>
    /// 按默认数据目录（E:\WEN Sound Cleaner Data）建立服务，
    /// 并**按用户配置**决定要不要接入 WEN Audio Platform。
    ///
    /// ============================================================
    /// 【这是生产启动唯一的服务入口】
    /// ============================================================
    /// 它会读一次 <c>Database\platform-settings.json</c>：
    ///   · 文件不存在 / 内容损坏 / <c>enabled</c> 不为 true
    ///     → 走**完全不接入**的路径，行为与 V1.0.0 逐字节一致
    ///       （连一个 SDK 对象、一条管道都不会建）；
    ///   · 明确写着 <c>enabled: true</c>
    ///     → 走接入路径，**构造**网关 —— 但**仍然不连接**。
    ///       连接是 App 启动流程后面显式做的一步（见 <c>App.StartPlatformConnection</c>）。
    ///
    /// ⚠️ 读配置这件事不碰数据库、不建任何目录之外的东西 —— 一次小的文件读取而已；
    ///    读失败也只会得到「不接入」，绝不让启动失败。
    /// </summary>
    public static AppServices CreateDefault()
        => CreateFromSettings(
            AppPaths.Default,
            new WindowsRecycleBinService(),
            new RecycleBinLayout(CurrentUserSid()),
            directoryRecycleBin: null);

    /// <summary>
    /// 按指定数据目录建立服务，并**按该目录下的用户配置**决定要不要接入 Platform。
    ///
    /// ⚠️ 单独抽出来，是为了让「配置 → 要不要接入」这条判断能在测试里被断言 ——
    ///    <see cref="CreateDefault()"/> 走的是真实数据目录，测试碰不得。
    ///    生产的 <see cref="CreateDefault()"/> 与它**逻辑完全相同**，只是路径不同。
    ///
    /// <paramref name="paths"/> 指向的目录里若没有 <c>platform-settings.json</c>
    /// （或文件损坏），结果就是「不接入」。
    /// </summary>
    public static AppServices CreateFromSettings(
        AppPaths paths,
        IRecycleBinService recycleBin,
        IRecycleBinLocator recycleBinLocator,
        IDirectoryRecycleBinService? directoryRecycleBin = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var settings = new PlatformSettingsStore(paths.PlatformSettingsFile).Load();

        return CreateWithPlatform(
            paths,
            recycleBin,
            recycleBinLocator,
            directoryRecycleBin,
            settings.ToOptions());
    }

    /// <summary>
    /// 按指定数据目录建立服务，使用真正的 Windows 回收站实现。
    /// </summary>
    public static AppServices Create(AppPaths paths) => Create(paths, new WindowsRecycleBinService());

    /// <summary>
    /// 按指定数据目录建立服务，并指定回收站实现。
    ///
    /// 之所以把回收站实现做成可注入的：它是全程序唯一会动用户文件的地方。
    /// 测试里换成假的实现，跑完磁盘上一个文件都不会少 ——
    /// 包括「真的把主窗口开起来走一遍」的那种测试。
    ///
    /// <paramref name="journalMode"/> 同样只给测试用（默认 null ⇒ 完全沿用 SQLite 默认行为），
    /// 说明见 <see cref="DatabaseService"/> 的构造函数。
    /// </summary>
    public static AppServices Create(
        AppPaths paths,
        IRecycleBinService recycleBin,
        string? journalMode = null) =>
        Create(paths, recycleBin, new RecycleBinLayout(CurrentUserSid()), journalMode);

    /// <summary>
    /// 完整版本：回收站实现和回收站定位都能注入。
    ///
    /// 定位器单独可注入是必须的：它要把「这个文件属于哪个卷的回收站」算出来，
    /// 而算错的后果是「去另一个盘的回收站里找一个不存在的条目」——
    /// 那会静默地把一个本来能恢复的文件报成「无法恢复」。
    /// 所以它必须能在测试里被替换成「一个已知的假回收站目录」。
    /// </summary>
    public static AppServices Create(
        AppPaths paths,
        IRecycleBinService recycleBin,
        IRecycleBinLocator recycleBinLocator,
        string? journalMode = null) =>
        Create(paths, recycleBin, recycleBinLocator, directoryRecycleBin: null, journalMode);

    /// <summary>
    /// 最完整版本：目录回收能力也能单独注入。
    ///
    /// ============================================================
    /// 【directoryRecycleBin 为 null 时的行为】
    /// ============================================================
    /// 依次尝试：
    ///   1. 用显式传进来的那个；
    ///   2. 如果 <paramref name="recycleBin"/> 自己就实现了目录回收
    ///      （生产的 <c>WindowsRecycleBinService</c> 就是），直接用它 ——
    ///      这样生产环境不需要任何额外配置；
    ///   3. 否则用 <see cref="RefusingDirectoryRecycleBin"/>：一切都【明确失败】，
    ///      一个目录都不会被删。
    ///
    /// 第 3 条是刻意的：测试里注入的假回收站通常只实现文件那一个接口，
    /// 如果此时让依赖变成 null，Core 的服务就得处处判空 ——
    /// 而漏判的后果可能是静默地什么都没删却报告成功。
    /// 宁可让默认行为是「明确拒绝」，也不要让它是一个可能漏掉的分支。
    ///
    /// <paramref name="journalMode"/> 见 <see cref="DatabaseService"/> 的构造函数：
    /// 默认 null 表示不干预，生产行为完全不变；测试传 <c>"memory"</c>。
    /// </summary>
    public static AppServices Create(
        AppPaths paths,
        IRecycleBinService recycleBin,
        IRecycleBinLocator recycleBinLocator,
        IDirectoryRecycleBinService? directoryRecycleBin,
        string? journalMode = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(recycleBin);
        ArgumentNullException.ThrowIfNull(recycleBinLocator);

        paths.EnsureDirectoriesCreated();

        var database = new DatabaseService(paths.DatabaseFile, journalMode);
        database.Initialize();

        var directories = directoryRecycleBin
            ?? recycleBin as IDirectoryRecycleBinService
            ?? new RefusingDirectoryRecycleBin();

        return new AppServices(paths, database, recycleBin, directories, recycleBinLocator, platformOptions: null);
    }

    /// <summary>
    /// 建立服务，并【显式启用】WEN Audio Platform 接入。
    ///
    /// ⚠️ 单独开一个工厂方法，而不是给上面那些重载加一个可选参数：
    ///    可选参数会让 <c>Create(paths, recycleBin, null)</c> 这种调用在
    ///    「journalMode」和「platformOptions」之间产生歧义，编译期报错。
    ///    接入是一个【显式决定】，用显式的入口表达它最清楚。
    ///
    /// <paramref name="platformOptions"/> 的 <c>Enabled</c> 为 false 时，
    /// 行为与不传完全一致（不会创建任何 Platform 对象）。
    /// </summary>
    public static AppServices CreateWithPlatform(
        AppPaths paths,
        IRecycleBinService recycleBin,
        IRecycleBinLocator recycleBinLocator,
        IDirectoryRecycleBinService? directoryRecycleBin,
        PlatformIntegrationOptions platformOptions,
        string? journalMode = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(recycleBin);
        ArgumentNullException.ThrowIfNull(recycleBinLocator);
        ArgumentNullException.ThrowIfNull(platformOptions);

        paths.EnsureDirectoriesCreated();

        var database = new DatabaseService(paths.DatabaseFile, journalMode);
        database.Initialize();

        var directories = directoryRecycleBin
            ?? recycleBin as IDirectoryRecycleBinService
            ?? new RefusingDirectoryRecycleBin();

        return new AppServices(paths, database, recycleBin, directories, recycleBinLocator, platformOptions);
    }

    /// <summary>
    /// 当前用户的 SID。
    ///
    /// ============================================================
    /// 【绝对不许写死】
    /// ============================================================
    /// 回收站目录是 <c>&lt;盘符&gt;:\$Recycle.Bin\&lt;SID&gt;</c>。
    /// 写死一个 SID，在别人的机器上就会去翻【别人】的回收站 ——
    /// 轻则找不到文件，重则把别人的文件恢复到自己机器上。
    ///
    /// 取不到 SID（理论上不会发生）时返回空串：<see cref="RecycleBinLayout"/>
    /// 会拒绝空 SID，于是所有撤销请求都会被判为「不支持的位置」——
    /// 宁可什么都不做，也不要猜一个 SID 出来。
    /// </summary>
    private static string CurrentUserSid()
    {
        try
        {
            return System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
```


---

## 8. `tests/WENSoundCleaner.Tests/AppPathsTests.cs`

- 行数：62 ／ sha256(前12)：`6ec0b1d18ba4`
- 作用：断言了硬编码盘符 E://（S3-7）

```csharp
using WENSoundCleaner.Core;

namespace WENSoundCleaner.Tests;

/// <summary>
/// 数据目录规划测试。
/// 确保程序数据放在 E 盘，而不是 C 盘，并且与程序代码目录分离。
/// </summary>
public class AppPathsTests
{
    [Fact]
    public void Default_DataRoot_ShouldBeOnDriveE()
    {
        var paths = AppPaths.Default;

        Assert.Equal(@"E:\WEN Sound Cleaner Data", paths.DataRoot);
        Assert.StartsWith(@"E:\", paths.DataRoot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\", paths.DataRoot, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Default_DatabaseFile_ShouldBeInDatabaseSubfolder()
    {
        var paths = AppPaths.Default;

        Assert.Equal(@"E:\WEN Sound Cleaner Data\Database", paths.DatabaseDirectory);
        Assert.Equal(@"E:\WEN Sound Cleaner Data\Database\wensoundcleaner.db", paths.DatabaseFile);
        Assert.Equal(@"E:\WEN Sound Cleaner Data\Logs", paths.LogsDirectory);
        Assert.Equal(@"E:\WEN Sound Cleaner Data\Cache", paths.CacheDirectory);
        Assert.Equal(@"E:\WEN Sound Cleaner Data\Backup", paths.BackupDirectory);
    }

    [Fact]
    public void EnsureDirectoriesCreated_ShouldCreateAllFourDirectories()
    {
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "WENSoundCleanerTests",
            "apppaths-" + Guid.NewGuid().ToString("N"));

        try
        {
            var paths = new AppPaths(tempRoot);
            paths.EnsureDirectoriesCreated();

            Assert.True(Directory.Exists(paths.DataRoot));
            Assert.True(Directory.Exists(paths.DatabaseDirectory));
            Assert.True(Directory.Exists(paths.LogsDirectory));
            Assert.True(Directory.Exists(paths.CacheDirectory));
            Assert.True(Directory.Exists(paths.BackupDirectory));

            // 重复调用不应该报错
            paths.EnsureDirectoriesCreated();
        }
        finally
        {
            // 走 RealDelete：这台机器上 Directory.Delete 会把整棵目录树搬进回收站，
            // 每次跑测试都往回收站里倒垃圾（详见 RealDelete 上的实测表）。
            RealDelete.DirectoryTree(tempRoot);
        }
    }
}
```
