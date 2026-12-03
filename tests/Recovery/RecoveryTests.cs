using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Recovery;

/// <summary>
/// 恢复测试：崩溃（进程退出）后事件不丢失、游标保留、消费者可续传；
/// 迁移失败必须回滚（ADR-010）。
/// </summary>
public class RecoveryTests : IDisposable
{
    private readonly List<string> _created = [];

    private string NewDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wen-rec-{Guid.CreateVersion7():N}");
        _created.Add(path);
        return path;
    }

    public void Dispose()
    {
        // 连接池不清，目录里的 .db 仍被占用，删除会失败——留下的临时目录会一直堆在 %TEMP%。
        SqliteConnection.ClearAllPools();

        foreach (var directory in _created)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task CrashBeforeAck_EventsSurvive_Restart()
    {
        var dir = NewDir();
        var eventStore = new EventStore();
        const string appId = "wen.crash-app";

        // 运行期：写 3 条事件，ACK 到第 1 条
        EventEnvelope? first = null;
        EventEnvelope? last = null;
        await using (var db = new PlatformDatabase(StorageOptions.ForDirectory(dir)))
        {
            await db.InitializeAsync();
            for (var i = 1; i <= 3; i++)
            {
                var stored = await db.WriteAsync(ctx => eventStore.AppendAsync(ctx, Env($"evt-{i}")));
                first ??= stored;
                last = stored;
            }

            // 游标语义：已确认处理到 first.Sequence，后续事件须续传、一条不丢
            await db.WriteAsync(ctx => eventStore.SetConsumerCursorAsync(ctx, appId, first!.Sequence));
        }
        var firstSeq = first!.Sequence;
        var lastSeq = last!.Sequence;

        // 模拟崩溃后重启：新实例
        await using (var db = new PlatformDatabase(StorageOptions.ForDirectory(dir)))
        {
            await db.InitializeAsync();
            var missed = await db.ReadAsync(conn => eventStore.ReadForConsumerAsync(conn, appId));
            Assert.Equal(2, missed.Count); // 已 ACK 第 1 条，第 2、3 条续传
            Assert.Equal(firstSeq + 1, missed[0].Sequence); // 从游标下一条开始，不重不乱

            await db.WriteAsync(ctx => eventStore.SetConsumerCursorAsync(ctx, appId, lastSeq));
            var afterAck = await db.ReadAsync(conn => eventStore.ReadForConsumerAsync(conn, appId));
            Assert.Empty(afterAck);
        }
    }

    [Fact]
    public async Task MigrationFailure_RollsBack_KeepsData()
    {
        var dir = NewDir();
        await using (var db = new PlatformDatabase(StorageOptions.ForDirectory(dir)))
        {
            await db.InitializeAsync();

            var assetStore = new AssetStore();
            await db.WriteAsync(ctx => assetStore.UpsertAsync(ctx, new Asset
            {
                AssetId = AssetId.New(),
                Locations = [new AssetLocation { Path = @"C:\rec\a.wav", IsPrimary = true }],
                Metadata = new AssetMetadata { FileName = "a.wav" },
            }));

            // 注入一个会失败的迁移：版本号取"当前版本 + 1"，保证它一定处于待应用状态
            // （写死数字会在每次提升 Schema 版本后静默失效）
            var runner = new MigrationRunner(new IMigration[]
            {
                new Migration0001Initial(),
                new Migration0002ApplicationDocument(),
                new Migration0003AssetFileMap(),
                new FailingMigration(version: SchemaStatements.CurrentSchemaVersion + 1),
            });

            // v1.2 起迁移失败会包装成 MigrationFailedException（携带备份路径），
            // 原始失败原因保留在 InnerException，便于定位。
            var failure = await Assert.ThrowsAsync<MigrationFailedException>(() =>
                db.UnderWriteLockAsync(conn => runner.ApplyAsync(conn)));
            Assert.IsType<InvalidOperationException>(failure.InnerException);
            Assert.False(string.IsNullOrWhiteSpace(failure.BackupPath));
            Assert.True(File.Exists(failure.BackupPath));
            var version = await db.ReadAsync(async conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version";
                return (long)(await cmd.ExecuteScalarAsync())!;
            });
            // 失败的迁移不得推进版本，也不得留下半张表
            Assert.Equal(SchemaStatements.CurrentSchemaVersion, version);

            var broken = await db.ReadAsync(async conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='broken_table'";
                return (int)(long)(await cmd.ExecuteScalarAsync())!;
            });
            Assert.Equal(0, broken);

            var count = await db.ReadAsync(conn => assetStore.CountAsync(conn));
            Assert.Equal(1, count);
        }
    }

    [Fact]
    public async Task RepeatedMigration_Run_IsIdempotent()
    {
        var dir = NewDir();
        await using var db = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await db.InitializeAsync();
        await db.InitializeAsync(); // 第二次

        var count = await db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM schema_migrations";
            return (int)(long)(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, count);
    }

    private static EventEnvelope Env(string id) => new()
    {
        EventId = id,
        EventType = EventType.AssetCreated,
        SourceApplicationId = "rec-test",
        AssetId = AssetId.New(),
        Payload = new JsonObject(),
        IdempotencyKey = $"k-{id}",
    };

    private sealed class FailingMigration : IMigration
    {
        private readonly int _version;
        public FailingMigration(int version) => _version = version;
        public int Version => _version;
        public string Name => "failing";

        public Task ApplyAsync(Microsoft.Data.Sqlite.SqliteConnection connection, Microsoft.Data.Sqlite.SqliteTransaction transaction)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "CREATE TABLE broken_table (id INTEGER);";
            cmd.ExecuteNonQuery();
            throw new InvalidOperationException("simulated migration failure");
        }
    }
}
