using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Unit;

/// <summary>契约序列化 round-trip：公共模型必须无损通过 JSON-RPC 传输。</summary>
public class SerializationTests
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    [Fact]
    public void Asset_RoundTrips()
    {
        var asset = new Asset
        {
            AssetId = AssetId.New(),
            Content = ContentIdentity.Computed(new string('e', 64)),
            Locations = [new AssetLocation { Path = @"E:\lib\a.wav", IsPrimary = true, VolumeId = "E:" }],
            Metadata = new AssetMetadata { FileName = "a.wav", SampleRate = 44100, BitDepth = 16 },
            User = new UserMetadata
            {
                Tags = [new Tag { Name = "confirmed", Source = MetadataSource.User }],
                Favorite = true,
            },
            Libraries = [new LibraryRef { LibraryId = "lib-1", Name = "Main" }],
        };

        var json = JsonSerializer.Serialize(asset, Json);
        var back = JsonSerializer.Deserialize<Asset>(json, Json)!;

        Assert.Equal(asset.AssetId, back.AssetId);
        Assert.Equal(asset.Content.ContentId, back.Content.ContentId);
        Assert.Single(back.Locations);
        Assert.Equal(@"E:\lib\a.wav", back.Locations[0].Path);
        Assert.True(back.User.Favorite);
        Assert.Equal("confirmed", back.User.Tags[0].Name);
        Assert.Equal(MetadataSource.User, back.User.Tags[0].Source);
    }

    [Fact]
    public void EventEnvelope_RoundTrips()
    {
        var envelope = new EventEnvelope
        {
            EventId = EventId.New().ToString(),
            EventType = EventType.AssetMoved,
            SourceApplicationId = "wen.sound-cleaner",
            AssetId = AssetId.New(),
            ContentId = $"sha256:{new string('f', 64)}",
            Payload = JsonNode.Parse("""{"oldPath":"E:\\a.wav","newPath":"D:\\a.wav"}""")!.AsObject(),
            IdempotencyKey = "key-1",
            Sequence = 42,
        };

        var json = JsonSerializer.Serialize(envelope, Json);
        var back = JsonSerializer.Deserialize<EventEnvelope>(json, Json)!;

        Assert.Equal(envelope.EventId, back.EventId);
        Assert.Equal(EventType.AssetMoved, back.EventType);
        Assert.Equal(42, back.Sequence);
        Assert.Equal("E:\\a.wav", back.Payload["oldPath"]?.GetValue<string>());
    }

    [Fact]
    public void TaskResult_PartialFlag_Computed()
    {
        var full = new TaskResult { SuccessCount = 3, FailureCount = 0, SkippedCount = 0 };
        var partial = new TaskResult { SuccessCount = 2, FailureCount = 1, SkippedCount = 0 };
        var partialSkip = new TaskResult { SuccessCount = 2, FailureCount = 0, SkippedCount = 1 };

        Assert.False(full.IsPartial);
        Assert.True(partial.IsPartial);
        Assert.True(partialSkip.IsPartial);
    }

    [Fact]
    public void WireFormat_UsesCamelCase_AndDropsNulls()
    {
        var asset = new Asset { AssetId = AssetId.New() };
        var json = JsonSerializer.Serialize(asset, Json);
        Assert.Contains("\"assetId\"", json);
        Assert.DoesNotContain("\"sourceAssetId\":null", json);
    }

    [Fact]
    public void TaskRecord_RoundTrips()
    {
        var task = new TaskRecord
        {
            TaskId = TaskId.New().ToString(),
            Type = TaskType.OrganizeLibrary,
            SourceApplicationId = "wen.sound-library",
            TargetApplicationId = "wen.sound-cleaner",
            Status = TaskStatus.Running,
            InputAssets = [AssetId.New()],
        };

        var back = JsonSerializer.Deserialize<TaskRecord>(JsonSerializer.Serialize(task, Json), Json)!;
        Assert.Equal(task.TaskId, back.TaskId);
        Assert.Equal(TaskStatus.Running, back.Status);
        Assert.Single(back.InputAssets);
    }
}

/// <summary>错误码命名稳定性（协议冻结）。</summary>
public class ErrorCodeTests
{
    [Theory]
    [InlineData(ErrorCodes.AssetNotFound, "ASSET_NOT_FOUND")]
    [InlineData(ErrorCodes.TaskStateIllegal, "TASK_STATE_ILLEGAL")]
    [InlineData(ErrorCodes.CapabilityDenied, "CAPABILITY_DENIED")]
    [InlineData(ErrorCodes.VersionIncompatible, "VERSION_INCOMPATIBLE")]
    public void ErrorCodes_HaveStableNames(int code, string name)
    {
        Assert.Equal(name, ErrorCodes.NameOf(code));
    }

    [Fact]
    public void PlatformException_CarriesCode()
    {
        var ex = new PlatformException(ErrorCodes.AssetNotFound, "gone");
        Assert.Equal(ErrorCodes.AssetNotFound, ex.Code);
    }
}
