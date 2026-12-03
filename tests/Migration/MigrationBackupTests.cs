using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Migration;

/// <summary>
/// 迁移安全（ADR-013）：升级前备份 → 校验 → 失败不破坏原库 → 可从备份恢复。
/// 这些用例操作真实的 SQLite 文件，不使用内存库或 mock。
/// </summary>
public class MigrationBackupTests : IDisposable
{
    private readonly string _root;

    public MigrationBackupTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-migbak-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>一个合法的"下一版"迁移：只加一张表，用于验证正常升级会留备份。</summary>
    private sealed class TestMigrationV6 : IMigration
    {
        public int Version => 6;
        public string Name => "test-v6-add-marker";

        public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS test_v6_marker (id INTEGER PRIMARY KEY);";
            cmd.ExecuteNonQuery();
            return Task.CompletedTask;
        }
    }

    private sealed class FailingMigration : IMigration
    {
        public FailingMigration(int version) => Version = version;

        public int Version { get; }
        public string Name => "test-failing";

        public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction) =>
            throw new InvalidOperationException("simulated migration failure");
    }

    private async Task<AssetId> SeedAssetAsync(PlatformDatabase db)
    {
        var asset = new Asset
        {
            AssetId = AssetId.New(),
            Locations = [new AssetLocation { Path = @"E:\mig\seed.wav", IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = "seed.wav" },
        };
        var store = new AssetStore();
        await db.WriteAsync(ctx => store.UpsertAsync(ctx, asset));
        return asset.AssetId;
    }

    private static async Task<long> UserVersionAsync(string databasePath)
    {
        await using var conn = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<long> AssetCountAsync(string databasePath)
    {
        await using var conn = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM assets";
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<string> IntegrityAsync(string databasePath)
    {
        await using var conn = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        return (await cmd.ExecuteScalarAsync())?.ToString() ?? string.Empty;
    }

    [Fact]
    public async Task Fresh_Database_Does_Not_Create_Backup()
    {
        var dir = Path.Combine(_root, "fresh");
        await using var db = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await db.InitializeAsync();

        var backupDir = Path.Combine(dir, "backups");
        Assert.False(Directory.Exists(backupDir) && Directory.EnumerateFiles(backupDir).Any());
    }

    [Fact]
    public async Task Upgrade_Creates_Verifiable_Backup_Of_PreMigration_State()
    {
        var dir = Path.Combine(_root, "upgrade");
        await using var db = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await db.InitializeAsync();
        await SeedAssetAsync(db);

        var runner = new MigrationRunner(
            [
                new Migration0001Initial(),
                new Migration0002ApplicationDocument(),
                new Migration0003AssetFileMap(),
                new Migration0004CapabilityCatalog(),
                new Migration0005IncrementalScan(),
                new TestMigrationV6(),
            ]);

        await db.UnderWriteLockAsync(conn => runner.ApplyAsync(conn));

        Assert.False(string.IsNullOrWhiteSpace(runner.LastBackupPath));
        Assert.True(File.Exists(runner.LastBackupPath));
        Assert.Equal("ok", await IntegrityAsync(runner.LastBackupPath!));

        // 备份是"升级前"的快照：版本仍是 5，数据已包含种子资产
        Assert.Equal(5, await UserVersionAsync(runner.LastBackupPath!));
        Assert.Equal(1, await AssetCountAsync(runner.LastBackupPath!));

        // 升级后的库才是 6
        Assert.Equal(6, await UserVersionAsync(Path.Combine(dir, "platform.db")));
    }

    [Fact]
    public async Task Failed_Migration_Leaves_Original_Intact_And_Backup_Usable()
    {
        var dir = Path.Combine(_root, "failed");
        await using var db = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await db.InitializeAsync();
        var assetId = await SeedAssetAsync(db);

        var runner = new MigrationRunner(
            [
                new Migration0001Initial(),
                new Migration0002ApplicationDocument(),
                new Migration0003AssetFileMap(),
                new Migration0004CapabilityCatalog(),
                new Migration0005IncrementalScan(),
                new FailingMigration(6),
            ]);

        var failure = await Assert.ThrowsAsync<MigrationFailedException>(() =>
            db.UnderWriteLockAsync(conn => runner.ApplyAsync(conn)));

        Assert.True(File.Exists(failure.BackupPath));
        Assert.Equal("ok", await IntegrityAsync(failure.BackupPath!));

        // 原库仍可读、资产仍在、版本未推进
        var stillThere = await db.ReadAsync(conn => new AssetStore().GetAsync(conn, assetId));
        Assert.NotNull(stillThere);
        Assert.Equal(5, await UserVersionAsync(Path.Combine(dir, "platform.db")));
    }

    [Fact]
    public async Task Restore_From_Backup_Recovers_PreMigration_Database()
    {
        var dir = Path.Combine(_root, "restore");
        var dbPath = Path.Combine(dir, "platform.db");

        string backupPath;
        await using (var db = new PlatformDatabase(StorageOptions.ForDirectory(dir)))
        {
            await db.InitializeAsync();
            await SeedAssetAsync(db);

            var runner = new MigrationRunner(
                [
                    new Migration0001Initial(),
                    new Migration0002ApplicationDocument(),
                    new Migration0003AssetFileMap(),
                    new Migration0004CapabilityCatalog(),
                    new Migration0005IncrementalScan(),
                    new TestMigrationV6(),
                ]);
            await db.UnderWriteLockAsync(conn => runner.ApplyAsync(conn));
            backupPath = runner.LastBackupPath!;
        }

        SqliteConnection.ClearAllPools();

        // 模拟"升级后出事，回退到备份"：用备份覆盖主库
        File.Copy(backupPath, dbPath, overwrite: true);
        SqliteConnection.ClearAllPools();

        Assert.Equal(5, await UserVersionAsync(dbPath));
        Assert.Equal(1, await AssetCountAsync(dbPath));

        // 回退后的库能正常打开并补齐到当前 Schema（结构一致，不会卡死在中间状态）
        await using var reopened = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await reopened.InitializeAsync();
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, await UserVersionAsync(dbPath));
    }

    [Fact]
    public void Prune_Keeps_Only_Configured_Count_And_Never_Touches_Other_Files()
    {
        var dir = Path.Combine(_root, "prune");
        Directory.CreateDirectory(dir);

        for (var i = 0; i < 5; i++)
        {
            var file = Path.Combine(dir, $"platform-pre-v4-2026102{i}-000000.db");
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-i));
        }

        var unrelated = Path.Combine(dir, "user-manual-backup.db");
        File.WriteAllText(unrelated, "keep me");

        new MigrationBackupPolicy { KeepCount = 2 }.PruneOldBackups(dir);

        var remaining = Directory.GetFiles(dir, "platform-pre-v*.db");
        Assert.Equal(2, remaining.Length);
        Assert.True(File.Exists(unrelated)); // 只清理本策略命名的文件
    }
}
