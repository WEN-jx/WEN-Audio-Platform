using System.Collections.Concurrent;
using System.Text.Json;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 哪些写操作会产生哪些事件（event-protocol §3 的落地验证，真实管道 + 真实 Host）。
///
/// 这类错误不会报错：事件类型发错，调用方照样拿到 200，只是消费者按错误语义处理。
/// 例如「同目录改名」被发成 <c>AssetMoved</c>，Library 的重命名同步会认为整份素材换了位置，
/// 于是走全量重扫而不是改显示名。所以逐条钉住。
/// </summary>
[Collection("Integration")]
public class EventEmissionTests
{
    private readonly IntegrationHostFixture _fixture;

    public EventEmissionTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId, params Capability[] caps) => new()
    {
        ApplicationId = appId,
        DisplayName = appId,
        Version = "1.2.0",
        Kind = ApplicationKind.SoundLibrary,
        Capabilities = caps,
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), $"wen-emit-{Guid.CreateVersion7():N}");

    private static async Task<Asset> CreateAssetAsync(PlatformClient client, string path) =>
        await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = Path.GetFileName(path), Extension = ".wav" },
        });

    /// <summary>订阅并只收集本应用发出的事件，避免共享 Host 里其他测试的事件混进来。</summary>
    private sealed class EventCollector : IAsyncDisposable
    {
        private readonly ConcurrentQueue<EventEnvelope> _events = new();
        private readonly PlatformClient _client;

        private EventCollector(PlatformClient client) => _client = client;

        public static async Task<EventCollector> StartAsync(PlatformClient client, string appId)
        {
            var collector = new EventCollector(client);
            await client.SubscribeEventsAsync(envelope =>
            {
                if (envelope.SourceApplicationId == appId)
                {
                    collector._events.Enqueue(envelope);
                }

                return Task.CompletedTask;
            });
            return collector;
        }

        public async Task<EventEnvelope> WaitForAsync(EventType type, int timeoutSeconds = 5)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                if (TryFind(type) is { } found)
                {
                    return found;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException(
                $"未在 {timeoutSeconds}s 内收到 {type}；实际收到 [{string.Join(", ", _events.Select(e => e.EventType))}]");
        }

        public EventEnvelope? TryFind(EventType type) =>
            _events.FirstOrDefault(e => e.EventType == type);

        public IReadOnlyList<EventType> Types => [.. _events.Select(e => e.EventType)];

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Same_Directory_Rename_Emits_AssetRenamed_Not_AssetMoved()
    {
        const string appId = "test.emit.rename";
        await using var client = new PlatformClient(Options(
            appId, Capability.AssetManagement, Capability.Rename, Capability.Move));
        await client.ConnectAsync();

        var dir = TempDir();
        var before = Path.Combine(dir, "kick-01.wav");
        var after = Path.Combine(dir, "KICK_Close_01.wav");
        var asset = await CreateAssetAsync(client, before);

        await using var collector = await EventCollector.StartAsync(client, appId);

        await client.UpdateAssetLocationAsync(asset.AssetId, after, before);
        var ev = await collector.WaitForAsync(EventType.AssetRenamed);

        Assert.Equal(EventType.AssetRenamed, ev.EventType);
        Assert.Null(collector.TryFind(EventType.AssetMoved));
        Assert.Equal(asset.AssetId, ev.AssetId!.Value);

        var payload = ev.Payload.Deserialize<AssetRenamedPayload>(JsonDefaults.Wire)!;
        Assert.Equal("kick-01.wav", payload.OldFileName);
        Assert.Equal("KICK_Close_01.wav", payload.NewFileName);
        Assert.Equal(before, payload.OldPath);
        Assert.Equal(after, payload.NewPath);
    }

    [Fact]
    public async Task Cross_Directory_Move_Emits_AssetMoved()
    {
        const string appId = "test.emit.move";
        await using var client = new PlatformClient(Options(
            appId, Capability.AssetManagement, Capability.Rename, Capability.Move));
        await client.ConnectAsync();

        var before = Path.Combine(TempDir(), "impact.wav");
        var after = Path.Combine(TempDir(), "impact.wav");
        var asset = await CreateAssetAsync(client, before);

        await using var collector = await EventCollector.StartAsync(client, appId);

        await client.UpdateAssetLocationAsync(asset.AssetId, after, before);
        var ev = await collector.WaitForAsync(EventType.AssetMoved);

        Assert.Equal(EventType.AssetMoved, ev.EventType);
        Assert.Null(collector.TryFind(EventType.AssetRenamed));

        var payload = ev.Payload.Deserialize<AssetMovedPayload>(JsonDefaults.Wire)!;
        Assert.Equal(before, payload.OldPath);
        Assert.Equal(after, payload.NewPath);
    }

    [Fact]
    public async Task MoveAssetFile_Without_IsRename_Lets_Platform_Decide()
    {
        const string appId = "test.emit.infer";
        await using var client = new PlatformClient(Options(
            appId, Capability.AssetManagement, Capability.Rename, Capability.Move));
        await client.ConnectAsync();

        var dir = TempDir();
        var before = Path.Combine(dir, "snare.wav");
        var after = Path.Combine(dir, "SNARE_01.wav");
        var asset = await CreateAssetAsync(client, before);
        var bound = await client.BindAssetFileAsync(asset.AssetId, before);

        await using var collector = await EventCollector.StartAsync(client, appId);

        // 不传 isRename：平台按「目录是否相同」自己判定，不该因为参数缺省就当成移动
        await client.MoveAssetFileAsync(bound.FileId, after);
        var ev = await collector.WaitForAsync(EventType.AssetRenamed);

        Assert.Equal(EventType.AssetRenamed, ev.EventType);
        Assert.Null(collector.TryFind(EventType.AssetMoved));
        Assert.Equal(bound.FileId.Value, ev.Payload["fileId"]!.GetValue<string>());
        Assert.True(ev.Payload["isRename"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Derived_Version_Emits_Both_VersionCreated_And_RelationshipCreated()
    {
        const string appId = "test.emit.relation";
        await using var client = new PlatformClient(Options(
            appId, Capability.AssetManagement));
        await client.ConnectAsync();

        var source = await CreateAssetAsync(client, Path.Combine(TempDir(), "source.wav"));
        var derived = await CreateAssetAsync(client, Path.Combine(TempDir(), "derived.wav"));

        await using var collector = await EventCollector.StartAsync(client, appId);

        var hash = new string('b', 64);
        await client.CreateAssetVersionAsync(
            derived.AssetId, VersionChangeReason.Derived, hash,
            processingTool: "ffmpeg", sourceAssetId: source.AssetId);

        var versionEvent = await collector.WaitForAsync(EventType.AssetVersionCreated);
        var relationshipEvent = await collector.WaitForAsync(EventType.AssetRelationshipCreated);

        // 同一写事务里两条事件：版本在前、关系在后，sequence 必须递增且不重复
        Assert.True(relationshipEvent.Sequence > versionEvent.Sequence,
            $"关系事件应在版本事件之后（{relationshipEvent.Sequence} vs {versionEvent.Sequence}）");

        var payload = relationshipEvent.Payload.Deserialize<AssetRelationshipCreatedPayload>(JsonDefaults.Wire)!;
        Assert.Equal(derived.AssetId, payload.Relationship.FromAssetId);
        Assert.Equal(source.AssetId, payload.Relationship.ToAssetId);
        Assert.Equal(RelationshipKind.DerivedFrom, payload.Relationship.Kind);

        // 关系确实能查回来，事件不是凭空造的
        var relationships = await client.GetAssetRelationshipsAsync(derived.AssetId);
        Assert.Contains(relationships, r => r.RelationshipId == payload.Relationship.RelationshipId);
    }
}
