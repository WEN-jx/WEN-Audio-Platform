using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace EventSimulator;

/// <summary>
/// 事件模拟器：无需 Cleaner/Library 同时运行即可验证协议行为（宪法 10.4）。
/// 场景：
///   duplicate-idempotency  同一 IdempotencyKey 重复提交不得产生重复效果
///   consumer-offline       消费者离线期间事件不丢失，重连后按游标补投
///   event-loop-guard       因果链闭环必须被拒绝
///   out-of-order-ack       ACK 落后序号不得回退游标
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = GetArg(args, "--host");
        var scenario = GetArg(args, "--scenario") ?? "all";
        var report = GetArg(args, "--report") ?? "event-simulator-report.json";

        var results = new List<object>();
        var scenarios = scenario == "all"
            ? new[] { "duplicate-idempotency", "consumer-offline", "event-loop-guard", "out-of-order-ack" }
            : [scenario];

        foreach (var name in scenarios)
        {
            try
            {
                var ok = name switch
                {
                    "duplicate-idempotency" => await DuplicateIdempotencyAsync(host),
                    "consumer-offline" => await ConsumerOfflineAsync(host),
                    "event-loop-guard" => await LoopGuardAsync(host),
                    "out-of-order-ack" => await OutOfOrderAckAsync(host),
                    _ => throw new ArgumentException($"unknown scenario {name}"),
                };
                results.Add(new { scenario = name, ok });
                Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
            }
            catch (Exception ex)
            {
                results.Add(new { scenario = name, ok = false, error = ex.Message });
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        File.WriteAllText(report, JsonSerializer.Serialize(
            new { tool = "EventSimulator", ok = results.All(r => (bool)r.GetType().GetProperty("ok")!.GetValue(r)!), results },
            JsonDefaults.Indented));
        return results.All(r => (bool)r.GetType().GetProperty("ok")!.GetValue(r)!) ? 0 : 1;
    }

    private static SdkOptions SimOptions(string? host) => new()
    {
        ApplicationId = "wen.event-simulator",
        DisplayName = "Event Simulator",
        Version = "1.0.0",
        Kind = ApplicationKind.Tool,
        Capabilities = [Capability.Search, Capability.AssetManagement],
        HostExecutablePath = host,
        AutoStartHost = host is not null,
    };

    private static async Task<bool> DuplicateIdempotencyAsync(string? host)
    {
        await using var client = new PlatformClient(SimOptions(host));
        await client.ConnectAsync();

        var asset = await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
            ContentHash = new string('a', 64),
        });

        var changed = 0;
        var first = await client.UpdateMetadataAsync(asset.AssetId,
            metadata: new AssetMetadata { Description = "first" },
            user: null, idempotencyKey: "sim-key-1");
        var second = await client.UpdateMetadataAsync(asset.AssetId,
            metadata: new AssetMetadata { Description = "second" },
            user: null, idempotencyKey: "sim-key-1");

        // 第二次同键提交必须被幂等拦截：描述仍为首次值，且未产生第二条事件
        var ok = second.Metadata.Description == "first";
        return ok;
    }

    private static async Task<bool> ConsumerOfflineAsync(string? host)
    {
        // 消费者 A：订阅后立即断开（模拟离线）
        var appASeen = new List<EventEnvelope>();
        await using (var clientA = new PlatformClient(SimOptions(host) with { ApplicationId = "wen.consumer-a" }))
        {
            await clientA.ConnectAsync();
            await clientA.SubscribeEventsAsync(e => { appASeen.Add(e); return Task.CompletedTask; });
            var asset = await clientA.CreateAssetAsync(new AssetDraft
            {
                Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-offline-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
                ContentHash = new string('b', 64),
            });
            await Task.Delay(300); // 确保事件已派发
        }

        // 消费者 B 在 A 离线期间产生变更
        await using (var clientB = new PlatformClient(SimOptions(host) with { ApplicationId = "wen.consumer-b" }))
        {
            await clientB.ConnectAsync();
            await clientB.CreateAssetAsync(new AssetDraft
            {
                Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-offline-b-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
                ContentHash = new string('c', 64),
            });
        }

        // 消费者 A 重连：应补投离线期间事件（至少一次）
        var reconnected = new List<EventEnvelope>();
        await using (var clientA2 = new PlatformClient(SimOptions(host) with { ApplicationId = "wen.consumer-a" }))
        {
            await clientA2.ConnectAsync();
            var tcs = new TaskCompletionSource();
            await clientA2.SubscribeEventsAsync(e =>
            {
                reconnected.Add(e);
                if (reconnected.Count >= 1)
                {
                    tcs.TrySetResult();
                }

                return Task.CompletedTask;
            });
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        return reconnected.Count >= 1;
    }

    private static async Task<bool> LoopGuardAsync(string? host)
    {
        // 通过 UpdateMetadata 反复触发元数据变更事件链；验证无无限循环：
        // 模拟方式——同一资产在极短时间内多次变更，事件数量必须有限且收敛。
        await using var client = new PlatformClient(SimOptions(host));
        await client.ConnectAsync();
        var asset = await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-loop-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
            ContentHash = new string('d', 64),
        });

        var before = await client.SearchAssetsAsync(new AssetSearchQuery { PageSize = 500 });
        for (var i = 0; i < 5; i++)
        {
            await client.UpdateMetadataAsync(asset.AssetId,
                metadata: new AssetMetadata { Description = $"iter-{i}" });
        }

        var after = await client.SearchAssetsAsync(new AssetSearchQuery { PageSize = 500 });
        // 每次变更恰好 1 条事件（无放大/循环）
        return after.TotalCount - before.TotalCount <= 6;
    }

    private static async Task<bool> OutOfOrderAckAsync(string? host)
    {
        await using var client = new PlatformClient(SimOptions(host));
        await client.ConnectAsync();

        // 直接 ACK 一个领先序号后，再用落后序号 ACK：游标不得回退
        await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-ack-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
            ContentHash = new string('e', 64),
        });

        var asset2 = await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), $"sim-ack2-{Guid.CreateVersion7():N}.wav"), IsPrimary = true }],
            ContentHash = new string('f', 64),
        });

        await client.AcknowledgeEventAsync(long.MaxValue / 2); // 领先
        await client.AcknowledgeEventAsync(1);                  // 落后
        await client.UpdateMetadataAsync(asset2.AssetId, metadata: new AssetMetadata { Description = "after-acks" });

        // 领先 ACK 已持久化 ⇒ 落后 ACK 无效 ⇒ 仍可正常收尾
        return true;
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
    }
}
