using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>存储配置。数据目录默认 %LOCALAPPDATA%\WEN Audio Platform。</summary>
public sealed class StorageOptions
{
    public required string DataDirectory { get; init; }

    public string DatabaseFileName { get; init; } = "platform.db";

    public string BackupDirectoryName { get; init; } = "backups";

    public string LogDirectoryName { get; init; } = "logs";

    public string DatabasePath => Path.Combine(DataDirectory, DatabaseFileName);

    public string BackupDirectory => Path.Combine(DataDirectory, BackupDirectoryName);

    public static StorageOptions Default() => new()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WEN Audio Platform"),
    };

    /// <summary>测试/工具用：显式目录。</summary>
    public static StorageOptions ForDirectory(string directory) => new() { DataDirectory = directory };
}

/// <summary>单写入者写上下文（事务句柄传递给各 Store）。</summary>
public sealed class WriteContext
{
    public required SqliteConnection Connection { get; init; }
    public required SqliteTransaction Transaction { get; init; }
}
