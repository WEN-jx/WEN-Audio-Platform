using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace Contract;

/// <summary>
/// 契约测试：线格式（wire format）稳定性。
/// 契约即 JSON Schema 集（ADR-008）；这些测试是 schema 的可执行镜像：
/// 任何破坏线格式的改动都必须先改契约版本（ADR-010）。
/// </summary>
public class ContractTests
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    [Fact]
    public void Wire_IsCamelCase_And_NullDropping()
    {
        var asset = new Asset { AssetId = AssetId.Parse("11111111-1111-7111-8111-111111111111") };
        var json = JsonSerializer.Serialize(asset, Json);

        Assert.Contains("\"assetId\"", json);
        Assert.Contains("\"state\"", json);
        Assert.DoesNotContain("\"sourceAssetId\"", json); // null 字段不输出
        Assert.DoesNotContain("\"AssetId\"", json);
    }

    [Fact]
    public void Enums_Serialize_As_Strings()
    {
        var envelope = new EventEnvelope
        {
            EventId = "e1",
            EventType = EventType.AssetMoved,
            SourceApplicationId = "app",
            Payload = new JsonObject(),
            IdempotencyKey = "k",
        };
        var json = JsonSerializer.Serialize(envelope, Json);
        // 枚举值为 PascalCase 字符串（JsonStringEnumConverter 默认，与 ContentIdentity["status"]="Computed" 一致）
        Assert.Contains("\"AssetMoved\"", json);
        Assert.DoesNotContain("\"eventType\":1", json);
    }

    [Fact]
    public void AssetId_Serializes_As_BareUuid()
    {
        var id = AssetId.Parse("22222222-2222-7222-8222-222222222222");
        var json = JsonSerializer.Serialize(id, Json);
        Assert.Equal("\"22222222-2222-7222-8222-222222222222\"", json);
        Assert.Equal(id, JsonSerializer.Deserialize<AssetId>(json, Json));
    }

    [Fact]
    public void ContentId_Serializes_With_Scheme()
    {
        var id = ContentId.FromHash(new string('a', 64));
        var json = JsonSerializer.Serialize(id, Json);
        Assert.Equal($"\"sha256:{new string('a', 64)}\"", json);
        Assert.Equal(id, JsonSerializer.Deserialize<ContentId>(json, Json));
    }

    [Fact]
    public void ContentIdentity_ComputedContentId_OnWire()
    {
        var identity = ContentIdentity.Computed(new string('b', 64));
        var json = JsonSerializer.Serialize(identity, Json);
        var node = JsonNode.Parse(json)!.AsObject();
        Assert.Equal($"sha256:{new string('b', 64)}", node["contentId"]?.GetValue<string>());
        Assert.Equal("Computed", node["status"]?.GetValue<string>());
    }

    [Fact]
    public void TaskResult_IsPartial_NotOnWire_ButSemanticallyStable()
    {
        var result = new TaskResult { SuccessCount = 1, FailureCount = 1, SkippedCount = 0 };
        var node = JsonNode.Parse(JsonSerializer.Serialize(result, Json))!.AsObject();
        // IsPartial 是计算属性：不出现在线格式中（[JsonIgnore]）
        Assert.False(node.ContainsKey("isPartial"));
        Assert.True(result.IsPartial);
    }

    [Fact]
    public void EventEnvelope_HasAllRequiredEnvelopeFields()
    {
        var envelope = new EventEnvelope
        {
            EventId = EventId.New().ToString(),
            EventType = EventType.AssetCreated,
            SourceApplicationId = "wen.test",
            AssetId = AssetId.New(),
            Payload = new JsonObject { ["k"] = 1 },
            IdempotencyKey = "idem-1",
            CorrelationId = "corr-1",
            CausationId = "cause-1",
            Sequence = 7,
        };
        var node = JsonNode.Parse(JsonSerializer.Serialize(envelope, Json))!.AsObject();

        string[] required =
        [
            "eventId", "eventType", "schemaVersion", "sourceApplicationId", "sequence",
            "occurredAt", "payload", "idempotencyKey",
        ];
        foreach (var field in required)
        {
            Assert.True(node.ContainsKey(field), $"missing envelope field: {field}");
        }
    }

    [Fact]
    public void SchemaVersion_Embedded_In_Events()
    {
        var envelope = new EventEnvelope
        {
            EventId = "e",
            EventType = EventType.AssetCreated,
            SourceApplicationId = "app",
            Payload = new JsonObject(),
            IdempotencyKey = "k",
        };
        var node = JsonNode.Parse(JsonSerializer.Serialize(envelope, Json))!.AsObject();
        Assert.Equal(SchemaVersions.EventSchema, node["schemaVersion"]?.GetValue<string>());
    }
}
