using Microsoft.Data.Sqlite;

namespace WEN.Audio.Storage;

/// <summary>
/// Platform 数据库门面：连接工厂 + PRAGMA + 单写入者串行化 + 事务助手 + 备份。
/// 唯一写入者=Host（ADR-005）；WAL 模式支持多读者。
/// </summary>
public sealed class PlatformDatabase : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly string _connectionString;
    private SqliteConnection? _writeConnection;

    public StorageOptions Options { get; }

    public PlatformDatabase(StorageOptions options)
    {
        Options = options;
        Directory.CreateDirectory(options.DataDirectory);
        Directory.CreateDirectory(options.BackupDirectory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = options.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
        }.ToString();
    }

    /// <summary>打开写连接并执行迁移（幂等）。</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            _writeConnection = new SqliteConnection(_connectionString);
            await _writeConnection.OpenAsync(ct);
            ApplyPragmas(_writeConnection);
            await MigrationRunner.Default.ApplyAsync(_writeConnection);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static void ApplyPragmas(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>在读连接上执行只读操作（WAL：不阻塞写者）。</summary>
    public async Task<T> ReadAsync<T>(Func<SqliteConnection, Task<T>> body, CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        ApplyPragmas(connection);
        return await body(connection);
    }

    public async Task ReadAsync(Func<SqliteConnection, Task> body, CancellationToken ct = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        ApplyPragmas(connection);
        await body(connection);
    }

    /// <summary>串行化写事务：所有写操作经此方法（单写入者）。</summary>
    public async Task<T> WriteAsync<T>(Func<WriteContext, Task<T>> body, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            var connection = _writeConnection ?? throw new InvalidOperationException("Database not initialized.");
            using var tx = connection.BeginTransaction();
            try
            {
                var ctx = new WriteContext { Connection = connection, Transaction = tx };
                var result = await body(ctx);
                tx.Commit();
                return result;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task WriteAsync(Func<WriteContext, Task> body, CancellationToken ct = default) =>
        WriteAsync(async ctx =>
        {
            await body(ctx);
            return true;
        }, ct);

    /// <summary>在写闸门下对写连接执行任意操作（迁移器等低阶场景使用）。</summary>
    public async Task<T> UnderWriteLockAsync<T>(Func<SqliteConnection, Task<T>> body, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            var connection = _writeConnection ?? throw new InvalidOperationException("Database not initialized.");
            return await body(connection);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task UnderWriteLockAsync(Func<SqliteConnection, Task> body, CancellationToken ct = default) =>
        UnderWriteLockAsync(async conn =>
        {
            await body(conn);
            return true;
        }, ct);

    /// <summary>备份（SQLite backup API，WAL 安全），返回备份文件路径。</summary>
    public async Task<string> BackupAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Options.BackupDirectory);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var target = Path.Combine(Options.BackupDirectory, $"platform-{stamp}.db");

        await _writeGate.WaitAsync(ct);
        try
        {
            var connection = _writeConnection ?? throw new InvalidOperationException("Database not initialized.");
            await using var backupConnection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = target, Mode = SqliteOpenMode.ReadWriteCreate }.ToString());
            await backupConnection.OpenAsync(ct);
            connection.BackupDatabase(backupConnection);
        }
        finally
        {
            _writeGate.Release();
        }

        return target;
    }

    public async ValueTask DisposeAsync()
    {
        if (_writeConnection is not null)
        {
            await _writeConnection.CloseAsync();
            await _writeConnection.DisposeAsync();
        }

        _writeGate.Dispose();
    }
}
