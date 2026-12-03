using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>一次可测试的 Schema 迁移。</summary>
public interface IMigration
{
    int Version { get; }
    string Name { get; }

    /// <summary>在给定事务内执行迁移。</summary>
    Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction);
}

/// <summary>初始迁移：建全部 v1 表。</summary>
public sealed class Migration0001Initial : IMigration
{
    public int Version => 1;
    public string Name => "initial-schema-v1";

    public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var ddl in SchemaStatements.InitialTables)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = ddl;
            cmd.ExecuteNonQuery();
        }

        return Task.CompletedTask;
    }
}

/// <summary>v1.1 迁移：保存完整应用注册文档（域/能力声明/协议版本），旧行仍按列回退读取。</summary>
public sealed class Migration0002ApplicationDocument : IMigration
{
    public int Version => 2;
    public string Name => "application-registration-document-v1";

    public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "ALTER TABLE applications ADD COLUMN document TEXT NULL;";
        cmd.ExecuteNonQuery();
        return Task.CompletedTask;
    }
}

/// <summary>v1.2 迁移：公共文件身份映射（asset_file_map）与事件投递失败记录。</summary>
public sealed class Migration0003AssetFileMap : IMigration
{
    public int Version => 3;
    public string Name => "asset-file-map-and-delivery-tracking-v1";

    public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var ddl in SchemaStatements.AssetFileMapTables)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = ddl;
            cmd.ExecuteNonQuery();
        }

        return Task.CompletedTask;
    }
}

/// <summary>v1.3 迁移：本机能力说明书（tools / locations / capabilities / verifications / runs）。</summary>
public sealed class Migration0004CapabilityCatalog : IMigration
{
    public int Version => 4;
    public string Name => "capability-catalog-v1";

    public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var ddl in SchemaStatements.CapabilityCatalogTables)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = ddl;
            cmd.ExecuteNonQuery();
        }

        return Task.CompletedTask;
    }
}

/// <summary>v1.4 迁移：增量扫描状态、扫描历史、音源库根目录、插件探测上报。</summary>
public sealed class Migration0005IncrementalScan : IMigration
{
    public int Version => 5;
    public string Name => "incremental-scan-and-probe-v1";

    public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var ddl in SchemaStatements.IncrementalScanTables)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = ddl;
            cmd.ExecuteNonQuery();
        }

        return Task.CompletedTask;
    }
}

/// <summary>迁移执行器：按版本顺序应用；迁移前强制备份，失败回滚且原库不受损。</summary>
public sealed class MigrationRunner
{
    private readonly IEnumerable<IMigration> _migrations;
    private readonly MigrationBackupPolicy _backupPolicy;

    public MigrationRunner(
        IEnumerable<IMigration>? migrations = null,
        MigrationBackupPolicy? backupPolicy = null)
    {
        _migrations = migrations ??
        [
            new Migration0001Initial(),
            new Migration0002ApplicationDocument(),
            new Migration0003AssetFileMap(),
            new Migration0004CapabilityCatalog(),
            new Migration0005IncrementalScan(),
        ];
        _backupPolicy = backupPolicy ?? MigrationBackupPolicy.Default;
    }

    public static MigrationRunner Default => new();

    /// <summary>最近一次迁移前备份文件路径（无备份时为 null），供 Host 日志与诊断展示。</summary>
    public string? LastBackupPath { get; private set; }

    public async Task ApplyAsync(SqliteConnection connection)
    {
        var applied = await GetAppliedVersionsAsync(connection);
        var pending = _migrations
            .Where(m => !applied.Contains(m.Version))
            .OrderBy(m => m.Version)
            .ToList();

        if (pending.Count == 0)
        {
            await SyncUserVersionAsync(connection);
            return;
        }

        // 迁移前备份：仅当库里已有本项目的历史迁移记录（即真实存量库）才需要。
        // 全新库没有可丢失的数据，备份只会制造噪音文件。
        LastBackupPath = null;
        if (applied.Count > 0)
        {
            LastBackupPath = _backupPolicy.Enabled
                ? await CreateVerifiedBackupAsync(connection, pending[^1].Version)
                : null;
        }

        foreach (var migration in pending)
        {
            using var tx = connection.BeginTransaction();
            try
            {
                await migration.ApplyAsync(connection, tx);

                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO schema_migrations (version, name, applied_at) VALUES ($v, $n, $t)";
                cmd.Parameters.AddWithValue("$v", migration.Version);
                cmd.Parameters.AddWithValue("$n", migration.Name);
                cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();

                tx.Commit();
            }
            catch (Exception ex)
            {
                try
                {
                    tx.Rollback();
                }
                catch (InvalidOperationException)
                {
                    // 连接已断开时 Rollback 可能抛异常；原始失败原因更重要，不要覆盖。
                }

                throw new MigrationFailedException(migration, LastBackupPath, ex);
            }
        }

        await SyncUserVersionAsync(connection);

        if (LastBackupPath is not null)
        {
            _backupPolicy.PruneOldBackups(Path.GetDirectoryName(LastBackupPath)!);
        }
    }

    /// <summary>
    /// 迁移前备份，并验证备份可用（完整性检查 + 迁移表版本一致）。
    /// 备份失败即中止迁移——宁可不升级，也不能在没有退路的情况下改结构。
    /// </summary>
    private async Task<string> CreateVerifiedBackupAsync(SqliteConnection connection, int targetVersion)
    {
        var directory = _backupPolicy.ResolveDirectory(connection);
        Directory.CreateDirectory(directory);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var target = Path.Combine(directory, $"platform-pre-v{targetVersion}-{stamp}.db");
        if (File.Exists(target))
        {
            target = Path.Combine(directory, $"platform-pre-v{targetVersion}-{stamp}-{Guid.NewGuid():N}.db");
        }

        try
        {
            await using var backup = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = target,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                }.ToString());
            await backup.OpenAsync();
            connection.BackupDatabase(backup);
        }
        catch (Exception ex)
        {
            throw new MigrationBackupException(target, ex);
        }

        await VerifyBackupAsync(target, connection);
        return target;
    }

    private static async Task VerifyBackupAsync(string backupPath, SqliteConnection source)
    {
        await using var backup = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = backupPath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await backup.OpenAsync();

        using (var check = backup.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check;";
            var result = Convert.ToString(await check.ExecuteScalarAsync());
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new MigrationBackupException(backupPath,
                    new InvalidDataException($"Backup integrity check failed: {result}"));
            }
        }

        // 迁移表行数必须与原库一致，否则备份是"空壳"。
        var sourceRows = await CountMigrationsAsync(source);
        var backupRows = await CountMigrationsAsync(backup);
        if (sourceRows != backupRows)
        {
            throw new MigrationBackupException(backupPath,
                new InvalidDataException(
                    $"Backup schema_migrations mismatch (source={sourceRows}, backup={backupRows})."));
        }
    }

    private static async Task<long> CountMigrationsAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='schema_migrations'";
        if (await cmd.ExecuteScalarAsync() is null or DBNull)
        {
            return 0;
        }

        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM schema_migrations";
        return Convert.ToInt64(await count.ExecuteScalarAsync());
    }

    private async Task SyncUserVersionAsync(SqliteConnection connection)
    {
        // user_version 与最高迁移版本对齐（Cleaner 也使用该约定）
        var maxVersion = _migrations.Max(m => m.Version);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA user_version = {maxVersion};";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<HashSet<int>> GetAppliedVersionsAsync(SqliteConnection connection)
    {
        var result = new HashSet<int>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT name FROM sqlite_master WHERE type='table' AND name='schema_migrations'";
        var exists = cmd.ExecuteScalar() is not null;
        if (!exists)
        {
            return result;
        }

        using var cmd2 = connection.CreateCommand();
        cmd2.CommandText = "SELECT version FROM schema_migrations";
        using var reader = cmd2.ExecuteReader();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetInt32(0));
        }

        return result;
    }
}
