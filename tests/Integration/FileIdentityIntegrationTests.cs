using System.Text.Json;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Integration;

/// <summary>
/// 真实链路验证（真实命名管道 + 真实 SQLite + 真实 SDK）：
/// 公共文件身份（ADR-012）与任务授权（ADR-014）。不使用 Mock 客户端。
/// </summary>
[Collection("Integration")]
public class FileIdentityIntegrationTests
{
    private readonly IntegrationHostFixture _fixture;

    public FileIdentityIntegrationTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId, ApplicationKind kind, params Capability[] caps) => new()
    {
        ApplicationId = appId,
        DisplayName = appId,
        Version = "1.2.0",
        Kind = kind,
        Capabilities = caps,
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static string NewPath(string name) =>
        Path.Combine(Path.GetTempPath(), $"wen-file-{Guid.CreateVersion7():N}", name);

    private static async Task<Asset> CreateAssetAsync(PlatformClient client, string path) =>
        await client.CreateAssetAsync(new AssetDraft
        {
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = Path.GetFileName(path), Extension = ".wav" },
        });

    [Fact]
    public async Task Rename_Keeps_FileId_And_Emits_AssetRenamed()
    {
        await using var client = new PlatformClient(Options(
            "test.v12.rename", ApplicationKind.SoundLibrary,
            Capability.AssetManagement, Capability.Rename, Capability.Move, Capability.Search));
        await client.ConnectAsync();

        var before = NewPath("door-01.wav");
        var after = NewPath("DOOR_Close_01.wav");
        var asset = await CreateAssetAsync(client, before);

        var bound = await client.BindAssetFileAsync(asset.AssetId, before, fileSize: 1024);
        Assert.Equal(asset.AssetId, bound.AssetId);

        var renamedEvent = new TaskCompletionSource<EventEnvelope>();
        await client.SubscribeEventsAsync(e =>
        {
            if (e.EventType == EventType.AssetRenamed && e.SourceApplicationId == "test.v12.rename")
            {
                renamedEvent.TrySetResult(e);
            }

            return Task.CompletedTask;
        });

        var moved = await client.MoveAssetFileAsync(bound.FileId, after, isRename: true);

        Assert.Equal(bound.FileId, moved.FileId);              // 身份不变
        Assert.NotEqual(bound.LocationId, moved.LocationId);   // 位置是新事实
        Assert.Equal(after, moved.Path);

        var ev = await renamedEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(ev.AssetId);
        Assert.Equal(asset.AssetId, ev.AssetId!.Value);

        var payload = ev.Payload.Deserialize<JsonElement>();
        Assert.Equal(bound.FileId.Value, payload.GetProperty("fileId").GetString());
        Assert.Equal(before, payload.GetProperty("previousPath").GetString());

        // 历史位置保留，当前位置只有一条
        var history = await client.ListAssetFilesAsync(asset.AssetId, includeHistory: true);
        Assert.Equal(2, history.Count);
        Assert.Single(history, r => r.State == AssetFileState.Superseded && r.Path == before);

        var current = await client.ListAssetFilesAsync(asset.AssetId, includeHistory: false);
        Assert.Single(current);
        Assert.Equal(AssetFileState.Active, current[0].State);

        // 按路径反查：新路径认得出，旧路径不再作为当前位置返回
        var lookup = await client.GetAssetFileByPathAsync(after);
        Assert.True(lookup.Found);
        Assert.Equal(bound.FileId, lookup.File!.FileId);

        var oldLookup = await client.GetAssetFileByPathAsync(before);
        Assert.False(oldLookup.Found);
    }

    [Fact]
    public async Task Bind_Is_Idempotent_Over_Real_Pipe()
    {
        await using var client = new PlatformClient(Options(
            "test.v12.bind", ApplicationKind.SoundCleaner,
            Capability.Scan, Capability.AssetManagement));
        await client.ConnectAsync();

        var path = NewPath("amb-rain-01.wav");
        var asset = await CreateAssetAsync(client, path);

        var first = await client.BindAssetFileAsync(asset.AssetId, path);
        var second = await client.BindAssetFileAsync(asset.AssetId, path);

        Assert.Equal(first.FileId, second.FileId);
        Assert.Equal(first.LocationId, second.LocationId);
    }

    [Fact]
    public async Task Same_Path_Cannot_Be_Silently_Rebound_To_Another_Asset()
    {
        await using var client = new PlatformClient(Options(
            "test.v12.conflict", ApplicationKind.SoundCleaner,
            Capability.Scan, Capability.AssetManagement, Capability.Organize));
        await client.ConnectAsync();

        var shared = NewPath("shared.wav");
        var a = await CreateAssetAsync(client, shared);
        var b = await CreateAssetAsync(client, NewPath("other.wav"));

        await client.BindAssetFileAsync(a.AssetId, shared);

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() =>
            client.BindAssetFileAsync(b.AssetId, shared));
        Assert.Equal(ErrorCodes.AssetFilePathConflict, ex.Code);
    }

    [Fact]
    public async Task Task_Mutations_Are_Restricted_To_Participants()
    {
        await using var library = new PlatformClient(Options(
            "test.v12.library", ApplicationKind.SoundLibrary,
            Capability.AssetManagement, Capability.Organize, Capability.Search));
        await using var cleaner = new PlatformClient(Options(
            "test.v12.cleaner", ApplicationKind.SoundCleaner,
            Capability.Organize, Capability.Move));
        await using var stranger = new PlatformClient(Options(
            "test.v12.stranger", ApplicationKind.ThirdParty, Capability.Search));
        await library.ConnectAsync();
        await cleaner.ConnectAsync();
        await stranger.ConnectAsync();

        var asset = await CreateAssetAsync(library, NewPath("task-target.wav"));
        var task = await library.CreateTaskAsync(new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = "test.v12.cleaner",
            InputAssets = [asset.AssetId],
        });

        // 第三方：不能伪造失败、不能取消、不能读
        var failEx = await Assert.ThrowsAsync<PlatformCallException>(() =>
            stranger.FailTaskAsync(task.TaskId, new TaskError { Code = "X", Message = "伪造" }));
        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, failEx.Code);

        var cancelEx = await Assert.ThrowsAsync<PlatformCallException>(() =>
            stranger.CancelTaskAsync(task.TaskId, "越权取消"));
        Assert.Equal(ErrorCodes.TaskNotAuthorized, cancelEx.Code);

        var readEx = await Assert.ThrowsAsync<PlatformCallException>(() =>
            stranger.GetTaskAsync(task.TaskId));
        Assert.Equal(ErrorCodes.TaskNotAuthorized, readEx.Code);

        // 发起方也不能把任务判为失败（那是执行方的职责）
        var sourceFailEx = await Assert.ThrowsAsync<PlatformCallException>(() =>
            library.FailTaskAsync(task.TaskId, new TaskError { Code = "X", Message = "发起方代判" }));
        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, sourceFailEx.Code);

        // 执行方按正规流程推进并判失败
        await cleaner.AcceptTaskAsync(task.TaskId);
        await cleaner.UpdateTaskStatusAsync(task.TaskId, TaskStatus.Running);
        var failed = await cleaner.FailTaskAsync(task.TaskId, new TaskError
        {
            Code = "DISK_OFFLINE",
            Message = "目标磁盘不可用",
        });
        Assert.Equal(TaskStatus.Failed, failed.Status);

        // 重复上报同一失败不报错
        var again = await cleaner.FailTaskAsync(task.TaskId, new TaskError
        {
            Code = "DISK_OFFLINE",
            Message = "目标磁盘不可用",
        });
        Assert.Equal(TaskStatus.Failed, again.Status);
    }

    [Fact]
    public async Task Delivery_Failures_Are_Queryable()
    {
        await using var client = new PlatformClient(Options(
            "test.v12.diag", ApplicationKind.ThirdParty, Capability.Search));
        await client.ConnectAsync();

        var failures = await client.GetDeliveryFailuresAsync("test.v12.diag");
        Assert.NotNull(failures); // 正常在线时为空集合，不得抛错
    }
}
