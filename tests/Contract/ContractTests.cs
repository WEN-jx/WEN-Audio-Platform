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

    [Fact]
    public void DomainEvent_Serializes_Domain_EventName_And_ObjectRefs()
    {
        var envelope = new EventEnvelope
        {
            EventId = "e-domain",
            EventType = EventType.DomainEvent,
            SchemaVersion = SchemaVersions.DomainEvent,
            SourceApplicationId = "wen.audio-bus",
            Domain = PlatformDomains.AudioBus,
            EventName = "audio-bus.device-added",
            Subject = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioDevice,
                Id = "device-1",
            },
            Objects =
            [
                new PlatformObjectRef
                {
                    Domain = PlatformDomains.AudioBus,
                    Type = PlatformObjectTypes.AudioSession,
                    Id = "session-1",
                },
            ],
            Payload = new JsonObject { ["state"] = "active" },
            IdempotencyKey = "k-domain",
        };

        var node = JsonNode.Parse(JsonSerializer.Serialize(envelope, Json))!.AsObject();
        Assert.Equal("DomainEvent", node["eventType"]?.GetValue<string>());
        Assert.Equal("1.1", node["schemaVersion"]?.GetValue<string>());
        Assert.Equal(PlatformDomains.AudioBus, node["domain"]?.GetValue<string>());
        Assert.Equal("audio-bus.device-added", node["eventName"]?.GetValue<string>());
        Assert.Equal("device-1", node["subject"]?["id"]?.GetValue<string>());
        Assert.Equal("session-1", node["objects"]?[0]?["id"]?.GetValue<string>());
        Assert.False(node.ContainsKey("assetId")); // 通用事件不强制 Sound Asset ID
    }

    [Fact]
    public void DomainTask_RoundTrips_With_ObjectRefs()
    {
        var input = new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioRouting,
            Id = "route-1",
        };
        var output = new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioSnapshot,
            Id = "snapshot-1",
        };
        var task = new TaskRecord
        {
            TaskId = "task-1",
            Type = TaskType.DomainTask,
            SchemaVersion = SchemaVersions.DomainTask,
            Domain = PlatformDomains.AudioBus,
            TaskName = "audio-bus.capture-snapshot",
            SourceApplicationId = "wen.sound-library",
            TargetApplicationId = "wen.audio-bus",
            Status = WEN.Audio.Contracts.TaskStatus.Completed,
            InputObjects = [input],
            OutputObjects = [output],
            Result = new TaskResult
            {
                SuccessCount = 1,
                FailureCount = 0,
                SkippedCount = 0,
                ObjectChanges =
                [
                    new TaskObjectChange { Object = output, ChangeKind = "created" },
                ],
                OutputObjects = [output],
            },
        };

        var json = JsonSerializer.Serialize(task, Json);
        var roundTrip = JsonSerializer.Deserialize<TaskRecord>(json, Json);
        Assert.NotNull(roundTrip);
        Assert.Equal(TaskType.DomainTask, roundTrip!.Type);
        Assert.Equal(SchemaVersions.DomainTask, roundTrip.SchemaVersion);
        Assert.Empty(roundTrip.InputAssets);
        Assert.Equal("route-1", Assert.Single(roundTrip.InputObjects).Id);
        Assert.Equal("snapshot-1", Assert.Single(roundTrip.OutputObjects).Id);
        Assert.Equal("created", Assert.Single(roundTrip.Result!.ObjectChanges).ChangeKind);
    }

    // ---------------- v1.2 公共文件身份与投递诊断 ----------------

    [Fact]
    public void FileId_And_LocationId_Use_Bare_Uuid_Wire_Format()
    {
        var file = FileId.Parse("22222222-2222-7222-8222-222222222222");
        var loc = LocationId.Parse("33333333-3333-7333-8333-333333333333");
        var record = new AssetFileRecord
        {
            FileId = file,
            AssetId = AssetId.Parse("11111111-1111-7111-8111-111111111111"),
            LocationId = loc,
            Path = @"E:/lib/a.wav",
        };

        var json = JsonSerializer.Serialize(record, Json);

        Assert.Contains("\"fileId\":\"22222222-2222-7222-8222-222222222222\"", json);
        Assert.Contains("\"locationId\":\"33333333-3333-7333-8333-333333333333\"", json);
        Assert.Contains("\"state\":\"Active\"", json);

        var back = JsonSerializer.Deserialize<AssetFileRecord>(json, Json)!;
        Assert.Equal(file, back.FileId);
        Assert.Equal(loc, back.LocationId);
    }

    [Fact]
    public void Protocol_Advertises_File_Identity_And_Delivery_Tracking()
    {
        Assert.Contains(ProtocolFeatures.FileIdentity, ProtocolFeatures.All);
        Assert.Contains(ProtocolFeatures.DeliveryTracking, ProtocolFeatures.All);

        Assert.Equal("1.3", ProtocolVersions.Current);
        Assert.Equal("1.0", ProtocolVersions.MinClient); // 1.x 是增量版本，1.0 客户端仍可连
    }

    [Fact]
    public void File_Identity_Methods_Are_Named_Exactly()
    {
        Assert.Equal("BindAssetFile", Methods.BindAssetFile);
        Assert.Equal("MoveAssetFile", Methods.MoveAssetFile);
        Assert.Equal("ListAssetFiles", Methods.ListAssetFiles);
        Assert.Equal("GetAssetFileByPath", Methods.GetAssetFileByPath);
        Assert.Equal("GetDeliveryFailures", Methods.GetDeliveryFailures);
    }

    [Fact]
    public void Error_Codes_For_File_Identity_Are_Stable()
    {
        Assert.Equal(-32070, ErrorCodes.AssetFileNotFound);
        Assert.Equal(-32071, ErrorCodes.AssetFilePathConflict);
        Assert.Equal(-32024, ErrorCodes.TaskNotAuthorized);
        Assert.Equal("ASSET_FILE_PATH_CONFLICT", ErrorCodes.NameOf(ErrorCodes.AssetFilePathConflict));
        Assert.Equal("TASK_NOT_AUTHORIZED", ErrorCodes.NameOf(ErrorCodes.TaskNotAuthorized));
    }
}
