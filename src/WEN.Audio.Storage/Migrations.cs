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

/// <summary>迁移执行器：按版本顺序应用；失败自动回滚并保留备份。</summary>
public sealed class MigrationRunner
{
    private readonly IEnumerable<IMigration> _migrations;

    public MigrationRunner(IEnumerable<IMigration>? migrations = null)
    {
        _migrations = migrations ?? [new Migration0001Initial(), new Migration0002ApplicationDocument()];
    }

    public static MigrationRunner Default => new();

    public async Task ApplyAsync(SqliteConnection connection)
    {
        var applied = await GetAppliedVersionsAsync(connection);
        var pending = _migrations
            .Where(m => !applied.Contains(m.Version))
            .OrderBy(m => m.Version)
            .ToList();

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
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        // user_version 与最高迁移版本对齐（Cleaner 也使用该约定）
        var maxVersion = _migrations.Max(m => m.Version);
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA user_version = {maxVersion};";
            cmd.ExecuteNonQuery();
        }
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
