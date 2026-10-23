using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Events;

namespace Unit;

/// <summary>LoopGuard：因果链闭环必须拒绝（ADR-007 §5）。</summary>
public class LoopGuardTests
{
    private static EventEnvelope Event(
        string eventId, string app, EventType type, string assetId = "asset-1", string? causationId = null) =>
        new()
        {
            EventId = eventId,
            EventType = type,
            SourceApplicationId = app,
            AssetId = AssetId.Parse("11111111-1111-7111-8111-111111111111"),
            Payload = new JsonObject(),
            IdempotencyKey = $"key-{eventId}",
            CausationId = causationId,
        };

    [Fact]
    public void DistinctChain_Allowed()
    {
        var guard = new LoopGuard();
        Assert.True(guard.Allow(Event("e1", "library", EventType.AssetRenamed)));
        Assert.True(guard.Allow(Event("e2", "cleaner", EventType.AssetMetadataChanged, causationId: "e1")));
    }

    [Fact]
    public void SameSignature_InChain_Rejected()
    {
        var guard = new LoopGuard();
        Assert.True(guard.Allow(Event("e1", "library", EventType.AssetRenamed)));
        // 同一来源 + 同一类型 + 同一资产再次出现 ⇒ 循环
        Assert.False(guard.Allow(Event("e2", "library", EventType.AssetRenamed, causationId: "e1")));
    }

    [Fact]
    public void LongChain_DistinctSignatures_Allowed()
    {
        var guard = new LoopGuard();
        Assert.True(guard.Allow(Event("e1", "library", EventType.AssetRenamed)));
        Assert.True(guard.Allow(Event("e2", "cleaner", EventType.AssetMoved, causationId: "e1")));
        Assert.True(guard.Allow(Event("e3", "library", EventType.AssetMetadataChanged, causationId: "e2")));
    }

    [Fact]
    public void UnknownCausation_TreatedAsNewChain()
    {
        var guard = new LoopGuard();
        // Host 重启后因果方不在内存：不误判循环
        Assert.True(guard.Allow(Event("e9", "cleaner", EventType.AssetMoved, causationId: "lost")));
    }
}
