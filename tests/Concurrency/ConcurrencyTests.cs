using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Concurrency;

/// <summary>
/// 并发测试：单写入者串行化下，多线程写入不得产生丢失更新、乱序或重复序号。
/// （ADR-005：所有写经 PlatformDatabase.WriteAsync 串行队列。）
/// </summary>
public class ConcurrencyTests : IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;

    public ConcurrencyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-conc-{Guid.CreateVersion7():N}");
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
    public async Task ConcurrentAssetWrites_NoLostUpdates_UniqueSequences()
    {
        const int threads = 8;
        const int perThread = 25;
        var eventStore = new EventStore();
        var assetStore = new AssetStore();
        var allSequences = new System.Collections.Concurrent.ConcurrentBag<long>();
        var assetIds = new System.Collections.Concurrent.ConcurrentBag<string>();

        var tasks = Enumerable.Range(0, threads).Select(t => Task.Run(async () =>
        {
            for (var i = 0; i < perThread; i++)
            {
                var id = AssetId.New();
                assetIds.Add(id.Value);
                var asset = new Asset
                {
                    AssetId = id,
                    Locations = [new AssetLocation { Path = $@"C:\conc\{t}-{i}.wav", IsPrimary = true }],
                    Metadata = new AssetMetadata { FileName = $"{t}-{i}.wav" },
                };
                await _db.WriteAsync(async ctx =>
                {
                    await assetStore.UpsertAsync(ctx, asset);
                    var stored = await eventStore.AppendAsync(ctx, new EventEnvelope
                    {
                        EventId = EventId.New().ToString(),
                        EventType = EventType.AssetCreated,
                        SourceApplicationId = "conc-test",
                        AssetId = id,
                        Payload = new JsonObject(),
                        IdempotencyKey = Guid.CreateVersion7().ToString("N"),
                    });
                    allSequences.Add(stored.Sequence);
                });
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(threads * perThread, assetIds.Distinct().Count());
        Assert.Equal(threads * perThread, allSequences.Distinct().Count());

        var sequences = allSequences.OrderBy(s => s).ToArray();
        for (var i = 1; i < sequences.Length; i++)
        {
            Assert.True(sequences[i] > sequences[i - 1], "sequence must be strictly increasing");
        }

        var count = await _db.ReadAsync(conn => assetStore.CountAsync(conn));
        Assert.Equal(threads * perThread, count);
    }

    [Fact]
    public async Task ConcurrentReads_DoNotBlockWriter()
    {
        var assetStore = new AssetStore();
        var eventStore = new EventStore();

        var assetId = AssetId.New();
        await _db.WriteAsync(ctx => assetStore.UpsertAsync(ctx, new Asset
        {
            AssetId = assetId,
            Locations = [new AssetLocation { Path = @"C:\conc\read.wav", IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = "read.wav" },
        }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 50; i++)
            {
                await _db.ReadAsync(conn => assetStore.GetAsync(conn, assetId));
            }
        })).ToArray();

        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                await _db.WriteAsync(ctx => eventStore.AppendAsync(ctx, new EventEnvelope
                {
                    EventId = EventId.New().ToString(),
                    EventType = EventType.AssetMetadataChanged,
                    SourceApplicationId = "conc-test",
                    AssetId = assetId,
                    Payload = new JsonObject(),
                    IdempotencyKey = Guid.CreateVersion7().ToString("N"),
                }));
            }
        });

        await Task.WhenAll([.. readers, writer]);
    }
}
