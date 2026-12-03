using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Unit;

/// <summary>存储层测试：迁移、CRUD、事件日志、游标、幂等、路径查询。</summary>
public class StorageTests : IAsyncLifetime, IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;

    public StorageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-storage-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
    }

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        try
        {
            // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
            // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 清理失败不影响结果
        }
    }

    private Asset MakeAsset(string path, string? hash = null)
    {
        var id = AssetId.New();
        return new Asset
        {
            AssetId = id,
            Content = hash is null ? ContentIdentity.Pending() : ContentIdentity.Computed(hash),
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = Path.GetFileName(path) },
        };
    }

    [Fact]
    public async Task Initialize_CreatesSchema_AndIsIdempotent()
    {
        // 第二次初始化（幂等）
        await _db.InitializeAsync();
        var version = await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            return await cmd.ExecuteScalarAsync() is long v ? v : 0L;
        });
        Assert.Equal(SchemaStatements.CurrentSchemaVersion, version);
    }

    [Fact]
    public async Task Asset_UpsertAndGet_ByPath()
    {
        var store = new AssetStore();
        var asset = MakeAsset(@"E:\lib\a.wav", new string('a', 64));
        await _db.WriteAsync(ctx => store.UpsertAsync(ctx, asset));

        var byId = await _db.ReadAsync(conn => store.GetAsync(conn, asset.AssetId));
        Assert.NotNull(byId);
        Assert.Equal(asset.AssetId, byId!.AssetId);

        var byPath = await _db.ReadAsync(conn => store.GetByPathAsync(conn, @"E:\lib\a.wav"));
        Assert.NotNull(byPath);
        Assert.Equal(asset.AssetId, byPath!.AssetId);

        var byPathDifferentCase = await _db.ReadAsync(conn => store.GetByPathAsync(conn, @"e:\LIB\A.WAV"));
        Assert.NotNull(byPathDifferentCase); // NOCASE：Cleaner 现实世界 Windows 路径大小写不敏感
    }

    [Fact]
    public async Task Asset_Rename_UpdatesPath_KeepsAssetId()
    {
        var store = new AssetStore();
        var asset = MakeAsset(@"E:\lib\old.wav", new string('b', 64));
        await _db.WriteAsync(ctx => store.UpsertAsync(ctx, asset));

        var renamed = asset with
        {
            Locations = [new AssetLocation { Path = @"E:\lib\new.wav", IsPrimary = true }],
            Metadata = asset.Metadata with { FileName = "new.wav" },
        };
        await _db.WriteAsync(ctx => store.UpsertAsync(ctx, renamed));

        var byOld = await _db.ReadAsync(conn => store.GetByPathAsync(conn, @"E:\lib\old.wav"));
        var byNew = await _db.ReadAsync(conn => store.GetByPathAsync(conn, @"E:\lib\new.wav"));
        Assert.Null(byOld);
        Assert.NotNull(byNew);
        Assert.Equal(asset.AssetId, byNew!.AssetId);
        Assert.Equal(asset.Content.ContentId, byNew.Content.ContentId);
    }

    [Fact]
    public async Task Search_ByFileName()
    {
        var store = new AssetStore();
        await _db.WriteAsync(ctx => store.UpsertAsync(ctx, MakeAsset(@"E:\lib\door-close.wav", new string('c', 64))));
        await _db.WriteAsync(ctx => store.UpsertAsync(ctx, MakeAsset(@"E:\lib\car-horn.wav", new string('d', 64))));

        var result = await _db.ReadAsync(conn => store.SearchAsync(conn, new AssetSearchQuery { FileName = "door" }));
        Assert.Equal(1, result.TotalCount);
        Assert.Contains("door", result.Items[0].Metadata.FileName!);
    }

    [Fact]
    public async Task Events_AppendSequence_AndCursor()
    {
        var eventStore = new EventStore();
        var appId = "wen.test-app";

        EventEnvelope Make(string id) => new()
        {
            EventId = id,
            EventType = EventType.AssetCreated,
            SourceApplicationId = appId,
            AssetId = AssetId.New(),
            Payload = new JsonObject(),
            IdempotencyKey = $"k-{id}",
        };

        long s1 = 0, s2 = 0;
        await _db.WriteAsync(async ctx =>
        {
            s1 = (await eventStore.AppendAsync(ctx, Make("evt-1"))).Sequence;
            s2 = (await eventStore.AppendAsync(ctx, Make("evt-2"))).Sequence;
        });
        Assert.True(s2 > s1, "sequence must be strictly increasing");

        var missed = await _db.ReadAsync(conn => eventStore.ReadForConsumerAsync(conn, appId));
        Assert.Equal(2, missed.Count);

        await _db.WriteAsync(ctx => eventStore.SetConsumerCursorAsync(ctx, appId, s1));
        var afterAck = await _db.ReadAsync(conn => eventStore.ReadForConsumerAsync(conn, appId));
        Assert.Single(afterAck);
        Assert.Equal("evt-2", afterAck[0].EventId);
    }

    [Fact]
    public async Task Idempotency_Key_Deduplicates()
    {
        var eventStore = new EventStore();
        await _db.WriteAsync(ctx => eventStore.RecordIdempotencyKeyAsync(ctx, "dup-key", "metadata", "result-1"));

        var exists = await _db.WriteAsync(ctx => eventStore.IdempotencyKeyExistsAsync(ctx, "dup-key"));
        Assert.True(exists);

        var result = await _db.ReadAsync(conn => eventStore.GetIdempotencyResultAsync(conn, "dup-key"));
        Assert.Equal("result-1", result);
    }

    [Fact]
    public async Task Backup_ProducesFile()
    {
        var path = await _db.BackupAsync();
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);
    }

    [Fact]
    public async Task ApplicationStore_RoundTrips()
    {
        var store = new ApplicationStore();
        await _db.WriteAsync(ctx => store.UpsertRegistrationAsync(ctx, new ApplicationRegistration
        {
            ApplicationId = "wen.sound-cleaner",
            DisplayName = "WEN Sound Cleaner",
            Version = "1.6.0",
            Kind = ApplicationKind.SoundCleaner,
            Capabilities = [Capability.Scan, Capability.Organize],
            ProtocolVersion = "1.1",
            Domains =
            [
                new DomainDeclaration
                {
                    Domain = PlatformDomains.Asset,
                    ObjectTypes = [PlatformObjectTypes.Asset, PlatformObjectTypes.Folder],
                },
            ],
            CapabilityDeclarations =
            [
                new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
            ],
        }));

        var list = await _db.ReadAsync(conn => store.ListAsync(conn));
        var entry = Assert.Single(list);
        Assert.Equal("wen.sound-cleaner", entry.ApplicationId);
        Assert.Contains(Capability.Organize, entry.Capabilities);
        Assert.Equal("1.1", entry.ProtocolVersion);
        Assert.Equal(PlatformDomains.Asset, Assert.Single(entry.Domains).Domain);
        Assert.Contains(entry.CapabilityDeclarations, d => d.Name == CapabilityNames.TaskInitiator);
    }

    [Fact]
    public async Task ApplicationStore_Reads_Legacy_V1_Row_Without_Document()
    {
        var store = new ApplicationStore();
        await _db.WriteAsync(async ctx =>
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT INTO applications (application_id, display_name, version, kind, capabilities, registered_at, last_seen)
                VALUES ($id, $name, $ver, $kind, $caps, $t, $t)
                """;
            cmd.Parameters.AddWithValue("$id", "legacy.app");
            cmd.Parameters.AddWithValue("$name", "Legacy App");
            cmd.Parameters.AddWithValue("$ver", "1.0.0");
            cmd.Parameters.AddWithValue("$kind", (int)ApplicationKind.Tool);
            cmd.Parameters.AddWithValue("$caps", "[\"Search\"]");
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        });

        var list = await _db.ReadAsync(conn => store.ListAsync(conn));
        var entry = Assert.Single(list, e => e.ApplicationId == "legacy.app");
        Assert.Contains(Capability.Search, entry.Capabilities);
        Assert.Null(entry.ProtocolVersion);
        Assert.Empty(entry.Domains);
        Assert.Empty(entry.CapabilityDeclarations);
    }
}
