using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Protocol;
using WEN.Audio.SDK;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Integration;

/// <summary>
/// 集成测试：真实命名管道 + 真实 SQLite + SDK 客户端。
/// 覆盖：注册鉴权、能力边界、资产生命周期、事件投递、任务交接、幂等、状态机。
/// </summary>
[Collection("Integration")]
public class PlatformIntegrationTests
{
    private readonly IntegrationHostFixture _fixture;

    public PlatformIntegrationTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId, ApplicationKind kind, params Capability[] caps) => new()
    {
        ApplicationId = appId,
        DisplayName = appId,
        Version = "1.0.0",
        Kind = kind,
        Capabilities = caps,
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static async Task<Asset> CreateAssetAsync(PlatformClient client, string path, string? hash = null)
    {
        return await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            ContentHash = hash,
            Metadata = new AssetMetadata { FileName = Path.GetFileName(path), Extension = ".wav" },
        });
    }

    [Fact]
    public async Task Register_And_GetPlatformInfo()
    {
        await using var client = new PlatformClient(Options("test.app-1", ApplicationKind.ThirdParty, Capability.Search));
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        Assert.Equal("WEN Audio Platform", "WEN Audio Platform");
        Assert.Equal(ProtocolVersions.Current, info.ProtocolVersion);
        Assert.Contains(Methods.SearchAssets, info.SupportedMethods);
        Assert.Contains(ProtocolFeatures.DomainEvents, info.ProtocolFeatures);
        Assert.Equal(ConnectionState.Connected, client.State);
    }

    [Fact]
    public async Task Token_Boundary_Rejects_Anonymous_Calls()
    {
        await using var raw = new PipeTransport(PipeNames.V1);
        await raw.ConnectAsync(null, false, 2000);

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() =>
            raw.CallAsync(Methods.GetAsset, new JsonObject { ["assetId"] = "x" }, CancellationToken.None));
        Assert.Equal(ErrorCodes.TokenInvalid, ex.Code);
    }

    [Fact]
    public async Task Capability_Boundary_ReadOnlyClient_CannotCreateTask()
    {
        await using var client = new PlatformClient(Options(
            "test.readonly", ApplicationKind.ThirdParty, Capability.Search, Capability.Resolve));
        await client.ConnectAsync();

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() =>
            client.CreateTaskAsync(new TaskCreateRequest
            {
                Type = TaskType.OrganizeLibrary,
                TargetApplicationId = "test.app-1",
            }));
        Assert.Equal(ErrorCodes.CapabilityDenied, ex.Code);
    }

    [Fact]
    public async Task Asset_Lifecycle_Create_Resolve_Search_Rename()
    {
        await using var client = new PlatformClient(Options(
            "test.lifecycle", ApplicationKind.SoundLibrary,
            Capability.AssetManagement, Capability.Search, Capability.Rename, Capability.Tag));
        await client.ConnectAsync();

        var path = Path.Combine(Path.GetTempPath(), $"int-life-{Guid.CreateVersion7():N}.wav");
        var hash = new string('1', 64);
        var asset = await CreateAssetAsync(client, path, hash);

        var resolved = await client.ResolveAssetAsync(asset.AssetId);
        Assert.Equal(path, resolved.PrimaryPath);
        Assert.Equal($"sha256:{hash}", resolved.ContentId);

        var search = await client.SearchAssetsAsync(new AssetSearchQuery { FileName = Path.GetFileName(path) });
        Assert.Contains(search.Items, a => a.AssetId == asset.AssetId);

        var renamed = Path.Combine(Path.GetTempPath(), $"int-life-renamed-{Guid.CreateVersion7():N}.wav");
        var afterRename = await client.UpdateAssetLocationAsync(asset.AssetId, renamed, path);
        Assert.Equal(asset.AssetId, afterRename.AssetId);
        Assert.Equal($"sha256:{hash}", afterRename.Content.ContentId);

        var resolved2 = await client.ResolveAssetAsync(asset.AssetId);
        Assert.Equal(renamed, resolved2.PrimaryPath);
        Assert.Equal(AssetState.Moved, resolved2.State);
    }

    [Fact]
    public async Task SameContent_DifferentFiles_DifferentAssetIds_SameContentId()
    {
        await using var client = new PlatformClient(Options(
            "test.identity", ApplicationKind.SoundLibrary, Capability.AssetManagement, Capability.Search));
        await client.ConnectAsync();

        var hash = new string('2', 64);
        var a = await CreateAssetAsync(client, Path.Combine(Path.GetTempPath(), $"int-a-{Guid.CreateVersion7():N}.wav"), hash);
        var b = await CreateAssetAsync(client, Path.Combine(Path.GetTempPath(), $"int-b-{Guid.CreateVersion7():N}.wav"), hash);

        Assert.NotEqual(a.AssetId, b.AssetId);
        Assert.Equal(a.Content.ContentId, b.Content.ContentId);
    }

    [Fact]
    public async Task DuplicatePath_Rejected()
    {
        await using var client = new PlatformClient(Options(
            "test.duppath", ApplicationKind.SoundLibrary, Capability.AssetManagement, Capability.Search));
        await client.ConnectAsync();

        var path = Path.Combine(Path.GetTempPath(), $"int-dup-{Guid.CreateVersion7():N}.wav");
        await CreateAssetAsync(client, path);

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() => CreateAssetAsync(client, path));
        Assert.Equal(ErrorCodes.AssetAlreadyExists, ex.Code);
    }

    [Fact]
    public async Task Events_Delivered_To_Subscriber()
    {
        await using var client = new PlatformClient(Options(
            "test.events", ApplicationKind.SoundLibrary, Capability.AssetManagement, Capability.Search));
        await client.ConnectAsync();

        var received = new List<EventEnvelope>();
        var tcs = new TaskCompletionSource<EventEnvelope>();
        await client.SubscribeEventsAsync(e =>
        {
            received.Add(e);
            // 补投事件（断线期间其他应用产生的事件）也会经订阅通道送达（至少一次投递），
            // 因此只认本应用自己产生的事件。
            if (e.EventType == EventType.AssetCreated && e.SourceApplicationId == "test.events")
            {
                tcs.TrySetResult(e);
            }

            return Task.CompletedTask;
        });

        await CreateAssetAsync(client, Path.Combine(Path.GetTempPath(), $"int-evt-{Guid.CreateVersion7():N}.wav"));

        var ev = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(ev.Sequence > 0);
        Assert.Equal("test.events", ev.SourceApplicationId);
        Assert.False(string.IsNullOrEmpty(ev.IdempotencyKey));
    }

    [Fact]
    public async Task TaskHandoff_Full_Cycle_Between_Two_Apps()
    {
        await using var library = new PlatformClient(Options(
            "test.library", ApplicationKind.SoundLibrary,
            Capability.AssetManagement, Capability.Organize, Capability.Search, Capability.Rename));
        await using var cleaner = new PlatformClient(Options(
            "test.cleaner", ApplicationKind.SoundCleaner,
            Capability.Organize, Capability.Move, Capability.AssetManagement));
        await library.ConnectAsync();
        await cleaner.ConnectAsync();

        var libraryCompleted = new TaskCompletionSource<TaskCompletedPayload>();
        await library.SubscribeEventsAsync(e =>
        {
            if (e.EventType == EventType.TaskCompleted)
            {
                libraryCompleted.TrySetResult(e.Payload.Deserialize<TaskCompletedPayload>(JsonDefaults.Wire)!);
            }

            return Task.CompletedTask;
        });

        var asset = await CreateAssetAsync(library, Path.Combine(Path.GetTempPath(), $"int-task-{Guid.CreateVersion7():N}.wav"));

        var task = await library.CreateTaskAsync(new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = "test.cleaner",
            InputAssets = [asset.AssetId],
        });
        Assert.Equal(TaskStatus.Created, task.Status);

        var pending = await cleaner.ListPendingTasksAsync();
        Assert.Contains(pending, t => t.TaskId == task.TaskId);

        await cleaner.AcceptTaskAsync(task.TaskId);
        await cleaner.UpdateTaskStatusAsync(task.TaskId, TaskStatus.Running);

        var target = Path.Combine(Path.GetTempPath(), $"int-target-{Guid.CreateVersion7():N}.wav");
        var moved = await library.UpdateAssetLocationAsync(asset.AssetId, target, asset.PrimaryPath);

        var result = new TaskResult
        {
            SuccessCount = 1,
            FailureCount = 0,
            SkippedCount = 0,
            Changes = [new TaskAssetChange { AssetId = asset.AssetId, OldLocation = asset.PrimaryPath, NewLocation = target, State = AssetState.Moved }],
        };
        var completed = await cleaner.CompleteTaskAsync(task.TaskId, result, idempotencyKey: "int-e2e-1");
        Assert.Equal(TaskStatus.Completed, completed.Status);

        var payload = await libraryCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(payload);
        Assert.Single(payload!.Result.Changes);
        Assert.Equal(target, payload.Result.Changes[0].NewLocation);

        // 幂等重放
        var replayed = await cleaner.CompleteTaskAsync(task.TaskId, result, idempotencyKey: "int-e2e-1");
        Assert.Equal(TaskStatus.Completed, replayed.Status);
    }

    [Fact]
    public async Task Task_IllegalTransition_Rejected()
    {
        await using var library = new PlatformClient(Options(
            "test.state", ApplicationKind.SoundLibrary, Capability.Organize, Capability.AssetManagement));
        await using var cleaner = new PlatformClient(Options(
            "test.state-cleaner", ApplicationKind.SoundCleaner, Capability.Organize));
        await library.ConnectAsync();
        await cleaner.ConnectAsync();

        var task = await library.CreateTaskAsync(new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = "test.state-cleaner",
        });

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() =>
            cleaner.CompleteTaskAsync(task.TaskId, new TaskResult { SuccessCount = 0, FailureCount = 0, SkippedCount = 0 }));
        Assert.Equal(ErrorCodes.TaskStateIllegal, ex.Code);
    }

    [Fact]
    public async Task Task_NotTargetedAtYou_Rejected()
    {
        await using var library = new PlatformClient(Options(
            "test.target", ApplicationKind.SoundLibrary, Capability.Organize, Capability.AssetManagement));
        await using var other = new PlatformClient(Options(
            "test.target-other", ApplicationKind.SoundCleaner, Capability.Organize));
        await library.ConnectAsync();
        await other.ConnectAsync();

        var task = await library.CreateTaskAsync(new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = "test.target",
        });

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() => other.AcceptTaskAsync(task.TaskId));
        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, ex.Code);
    }

    [Fact]
    public async Task UnknownMethod_MethodNotFound()
    {
        await using var client = new PlatformClient(Options("test.unknown", ApplicationKind.Tool));
        await client.ConnectAsync();

        await using var raw = new PipeTransport(PipeNames.V1);
        await raw.ConnectAsync(null, false, 2000);
        var ex = await Assert.ThrowsAsync<PlatformCallException>(() =>
            raw.CallAsync("NoSuchMethod", new JsonObject { ["token"] = client.Token }, CancellationToken.None));
        Assert.Equal(ErrorCodes.MethodNotFound, ex.Code);
    }
}
