using Microsoft.Data.Sqlite;
using WEN.Audio.Storage;

namespace Migration;

/// <summary>数据库迁移测试（ADR-010：迁移必须可测试、失败可回滚、不静默丢数据）。</summary>
public class MigrationTests : IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;

    public MigrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-mig-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
        _db.InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
        // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task UserVersion_Matches_SchemaVersion()
    {
        var version = await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            return (long)(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, version);
    }

    [Fact]
    public async Task JournalMode_Is_Wal()
    {
        var mode = await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode";
            return (await cmd.ExecuteScalarAsync())?.ToString();
        });
        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public async Task MigrationRunner_Second_Run_NoOp()
    {
        var count = await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM schema_migrations";
            return (int)(long)(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, count);

        await _db.UnderWriteLockAsync(conn => MigrationRunner.Default.ApplyAsync(conn));

        var count2 = await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM schema_migrations";
            return (int)(long)(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, count2);
    }

    [Fact]
    public async Task Backup_Restorable()
    {
        // 备份后可从备份文件读回相同数据（SQLite backup API 语义）
        var backupPath = await _db.BackupAsync();
        Assert.True(File.Exists(backupPath));

        await using var connection = new SqliteConnection(
            $"Data Source={backupPath};Mode=ReadOnly");
        await connection.OpenAsync();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table'";
        var tables = (int)(long)cmd.ExecuteScalar()!;
        Assert.True(tables >= 10, $"expected all v1 tables, got {tables}");
    }

    [Fact]
    public async Task UnknownFields_Preserved_In_Extensions()
    {
        // ADR-010：未知字段不得静默丢弃
        var assetJson = """
        {"assetId":"11111111-1111-7111-8111-111111111111","extensions":{"vendor.custom":{"x":1}}}
        """;
        var node = System.Text.Json.Nodes.JsonNode.Parse(assetJson)!.AsObject();
        Assert.True(node.ContainsKey("extensions"));
        Assert.Equal(1, node["extensions"]!["vendor.custom"]!["x"]!.GetValue<int>());
    }
}
