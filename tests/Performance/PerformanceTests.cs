using System.Diagnostics;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Performance;

/// <summary>
/// 性能基准（Stage 6，宪法 17.3：不得无依据宣称规模）。
/// 本机磁盘不稳（SoundCleaner 项目记录的内存硬件蓝屏史），故采用
/// 中等规模可复现基准；数字写入 reports/performance-results.md。
/// </summary>
public class PerformanceTests : IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;
    private static readonly string ReportDir = FindReportsDir();

    public PerformanceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-perf-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
        _db.InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task AssetCreate_2000_Throughput()
    {
        const int count = 2000;
        var assetStore = new AssetStore();
        var eventStore = new EventStore();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < count; i++)
        {
            await _db.WriteAsync(async ctx =>
            {
                var asset = new Asset
                {
                    AssetId = AssetId.New(),
                    Content = ContentIdentity.Computed(new string((char)('a' + i % 26), 64)),
                    Locations = [new AssetLocation { Path = $@"C:\perf\{i}.wav", IsPrimary = true }],
                    Metadata = new AssetMetadata { FileName = $"{i}.wav" },
                };
                await assetStore.UpsertAsync(ctx, asset);
                await eventStore.AppendAsync(ctx, new EventEnvelope
                {
                    EventId = EventId.New().ToString(),
                    EventType = EventType.AssetCreated,
                    SourceApplicationId = "perf",
                    AssetId = asset.AssetId,
                    Payload = new JsonObject(),
                    IdempotencyKey = Guid.CreateVersion7().ToString("N"),
                });
            });
        }

        sw.Stop();
        var perSec = count / sw.Elapsed.TotalSeconds;
        await WriteReportAsync($"AssetCreate: {count} assets (with event) in {sw.ElapsedMilliseconds} ms = {perSec:F0}/s");

        Assert.True(perSec > 100, $"throughput too low: {perSec:F0}/s");
    }

    [Fact]
    public async Task EventAppend_5000_Throughput()
    {
        const int count = 5000;
        var eventStore = new EventStore();
        var assetId = AssetId.New();
        var sw = Stopwatch.StartNew();

        await _db.WriteAsync(async ctx =>
        {
            for (var i = 0; i < count; i++)
            {
                await eventStore.AppendAsync(ctx, new EventEnvelope
                {
                    EventId = EventId.New().ToString(),
                    EventType = EventType.AssetMetadataChanged,
                    SourceApplicationId = "perf",
                    AssetId = assetId,
                    Payload = new JsonObject { ["i"] = i },
                    IdempotencyKey = Guid.CreateVersion7().ToString("N"),
                });
            }
        });

        sw.Stop();
        var perSec = count / sw.Elapsed.TotalSeconds;
        await WriteReportAsync($"EventAppend: {count} events in {sw.ElapsedMilliseconds} ms = {perSec:F0}/s");
        Assert.True(perSec > 1000, $"event throughput too low: {perSec:F0}/s");
    }

    [Fact]
    public async Task SearchLatency_2000Assets()
    {
        var assetStore = new AssetStore();
        for (var i = 0; i < 2000; i++)
        {
            await _db.WriteAsync(ctx => assetStore.UpsertAsync(ctx, new Asset
            {
                AssetId = AssetId.New(),
                Locations = [new AssetLocation { Path = $@"C:\perf\{i}.wav", IsPrimary = true }],
                Metadata = new AssetMetadata { FileName = $"perf-{i}.wav" },
            }));
        }

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 50; i++)
        {
            // 唯一名查询（LIKE 语义下精确命中 1 条）
            var result = await _db.ReadAsync(conn => assetStore.SearchAsync(conn, new AssetSearchQuery
            {
                FileName = "perf-1999", PageSize = 20,
            }));
            Assert.Equal(1, result.TotalCount);
        }

        sw.Stop();
        var avgMs = sw.ElapsedMilliseconds / 50.0;
        await WriteReportAsync($"SearchLatency: avg {avgMs:F2} ms/query over 2000 assets (50 queries)");
        Assert.True(avgMs < 50, $"search too slow: {avgMs:F2} ms");
    }

    private static async Task WriteReportAsync(string line)
    {
        Directory.CreateDirectory(ReportDir);
        await File.AppendAllTextAsync(Path.Combine(ReportDir, "performance-results.md"),
            $"- {DateTimeOffset.Now:yyyy-MM-dd HH:mm} {line}{Environment.NewLine}");
    }

    private static string FindReportsDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "WEN-Audio-Platform.slnx")))
            {
                return Path.Combine(dir, "reports");
            }

            dir = Path.GetDirectoryName(dir);
        }

        return "reports";
    }
}
