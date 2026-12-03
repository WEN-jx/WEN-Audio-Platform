using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Storage;
using WEN.Audio.Tasks;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Unit;

/// <summary>
/// 任务授权（ADR-014）：任务状态只能由参与者改动。
/// 规则：判失败只能执行方；取消可由发起方或执行方；读取仅限参与方。
/// </summary>
public class TaskAuthorizationTests : IAsyncLifetime, IDisposable
{
    private const string Source = "app.library";
    private const string Target = "app.cleaner";
    private const string Outsider = "app.stranger";

    private readonly string _root;
    private readonly PlatformDatabase _db;
    private readonly TaskManager _tasks;

    public TaskAuthorizationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-taskauth-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
        _tasks = new TaskManager(_db, new EventDispatcher(_db));
    }

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        try
        {
            // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
            // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<TaskRecord> CreateRunningTaskAsync()
    {
        var task = await _tasks.CreateAsync(Source, new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = Target,
        });

        await _tasks.AcceptAsync(Target, task.TaskId);
        return await _tasks.UpdateStatusAsync(Target, task.TaskId, TaskStatus.Running);
    }

    private async Task<int> CountEventsAsync(string type) =>
        await _db.ReadAsync(async conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM events WHERE type = $t";
            cmd.Parameters.AddWithValue("$t", type);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        });

    [Fact]
    public async Task Fail_By_Source_Is_Rejected()
    {
        var task = await CreateRunningTaskAsync();

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _tasks.FailAsync(Source, task.TaskId, new TaskError { Code = "x", Message = "注入失败" }));

        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, ex.Code);

        var reloaded = await _tasks.GetAsync(task.TaskId);
        Assert.Equal(TaskStatus.Running, reloaded!.Status); // 状态未被篡改
    }

    [Fact]
    public async Task Fail_By_Outsider_Is_Rejected()
    {
        var task = await CreateRunningTaskAsync();

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _tasks.FailAsync(Outsider, task.TaskId, new TaskError { Code = "x", Message = "伪造失败" }));

        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, ex.Code);
        Assert.Equal(0, await CountEventsAsync(nameof(EventType.TaskFailed)));
    }

    [Fact]
    public async Task Fail_By_Target_Succeeds_And_Is_Idempotent()
    {
        var task = await CreateRunningTaskAsync();
        var error = new TaskError { Code = "DISK_OFFLINE", Message = "磁盘断开" };

        var failed = await _tasks.FailAsync(Target, task.TaskId, error);
        Assert.Equal(TaskStatus.Failed, failed.Status);

        // 客户端重试同一次失败上报：不报错、不重复发事件
        var again = await _tasks.FailAsync(Target, task.TaskId, error);
        Assert.Equal(TaskStatus.Failed, again.Status);
        Assert.Equal(1, await CountEventsAsync(nameof(EventType.TaskFailed)));
    }

    [Fact]
    public async Task Cancel_Allowed_For_Source_And_Target_Only()
    {
        var task = await CreateRunningTaskAsync();

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _tasks.CancelAsync(Outsider, task.TaskId, "外部取消"));
        Assert.Equal(ErrorCodes.TaskNotAuthorized, ex.Code);

        var cancelled = await _tasks.CancelAsync(Source, task.TaskId, "用户放弃");
        Assert.Equal(TaskStatus.Cancelled, cancelled.Status);

        // 重复取消幂等
        var twice = await _tasks.CancelAsync(Source, task.TaskId, "用户放弃");
        Assert.Equal(TaskStatus.Cancelled, twice.Status);
        Assert.Equal(1, await CountEventsAsync(nameof(EventType.TaskCancelled)));
    }

    [Fact]
    public async Task Cancel_By_Target_Is_Allowed()
    {
        var task = await CreateRunningTaskAsync();

        var cancelled = await _tasks.CancelAsync(Target, task.TaskId, "执行方拒绝执行");
        Assert.Equal(TaskStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public async Task Read_Is_Restricted_To_Participants()
    {
        var task = await CreateRunningTaskAsync();

        var ok = await _tasks.GetForParticipantAsync(Source, task.TaskId);
        Assert.Equal(task.TaskId, ok.TaskId);

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _tasks.GetForParticipantAsync(Outsider, task.TaskId));
        Assert.Equal(ErrorCodes.TaskNotAuthorized, ex.Code);
    }

    [Fact]
    public async Task Accept_By_Outsider_Is_Rejected()
    {
        var task = await _tasks.CreateAsync(Source, new TaskCreateRequest
        {
            Type = TaskType.OrganizeLibrary,
            TargetApplicationId = Target,
        });

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _tasks.AcceptAsync(Outsider, task.TaskId));
        Assert.Equal(ErrorCodes.TaskNotTargetedAtYou, ex.Code);
    }
}
