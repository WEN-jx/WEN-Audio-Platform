using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>
/// 迁移备份策略（ADR-013）：升级结构前先留退路。
/// 默认备份到数据目录下的 backups\，保留最近 3 份迁移前备份。
/// </summary>
public sealed class MigrationBackupPolicy
{
    public static MigrationBackupPolicy Default { get; } = new();

    /// <summary>关闭后不做迁移前备份——仅限一次性的临时库/测试库使用。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>保留的迁移前备份份数（按文件名时间戳，越新越保留）。</summary>
    public int KeepCount { get; init; } = 3;

    /// <summary>显式备份目录；为空时取数据库所在目录下的 backups\。</summary>
    public string? DirectoryOverride { get; init; }

    public string ResolveDirectory(SqliteConnection connection)
    {
        if (!string.IsNullOrWhiteSpace(DirectoryOverride))
        {
            return DirectoryOverride;
        }

        var dataSource = connection.DataSource;
        var baseDirectory = string.IsNullOrWhiteSpace(dataSource)
            ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(dataSource)) ?? Directory.GetCurrentDirectory();

        return Path.Combine(baseDirectory, "backups");
    }

    /// <summary>清理超额的迁移前备份。只删本策略命名的文件，绝不触碰其他备份或用户数据。</summary>
    public void PruneOldBackups(string directory)
    {
        if (KeepCount <= 0 || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            var stale = Directory
                .EnumerateFiles(directory, "platform-pre-v*.db")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(KeepCount)
                .ToList();

            foreach (var file in stale)
            {
                File.Delete(file);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响迁移结果：多留几份备份不是风险。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>迁移失败：原始异常 + 备份位置一并抛出，便于用户按提示恢复。</summary>
public sealed class MigrationFailedException : Exception
{
    public MigrationFailedException(IMigration migration, string? backupPath, Exception inner)
        : base(BuildMessage(migration, backupPath, inner), inner)
    {
        MigrationVersion = migration.Version;
        MigrationName = migration.Name;
        BackupPath = backupPath;
    }

    public int MigrationVersion { get; }

    public string MigrationName { get; }

    /// <summary>可用于恢复的备份文件；为空表示本次迁移前没有存量数据可备份。</summary>
    public string? BackupPath { get; }

    private static string BuildMessage(IMigration migration, string? backupPath, Exception inner)
    {
        var recovery = backupPath is null
            ? "本次迁移前库为空，无需恢复。"
            : $"原库结构未被修改；如需回退，可用备份：{backupPath}";
        return $"Migration {migration.Version} ({migration.Name}) failed: {inner.Message}. {recovery}";
    }
}

/// <summary>备份不可用：备份失败或校验不通过时抛出，迁移不会继续。</summary>
public sealed class MigrationBackupException : Exception
{
    public MigrationBackupException(string backupPath, Exception inner)
        : base($"Pre-migration backup failed or is unusable ('{backupPath}'): {inner.Message}. " +
               "Migration aborted to protect existing data.", inner)
    {
        BackupPath = backupPath;
    }

    public string BackupPath { get; }
}
