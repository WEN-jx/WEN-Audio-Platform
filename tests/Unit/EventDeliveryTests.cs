using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Storage;

namespace Unit;

/// <summary>
/// 事件投递可靠性（ADR-014）：有限次重试 + 退避 + 失败记录 + 成功后清除。
/// 事件本体始终在 events 日志里，投递失败只影响"实时到达"，不影响"最终可达"。
/// </summary>
public class EventDeliveryTests : IAsyncLifetime, IDisposable
{
    private const string Subscriber = "app.subscriber";

    private readonly string _root;
    private readonly PlatformDatabase _db;
    private readonly EventStore _events = new();

    public EventDeliveryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-delivery-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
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

    private EventDispatcher NewDispatcher(int maxAttempts = 3) =>
        new(_db, new EventDeliveryOptions
        {
            MaxAttempts = maxAttempts,
            BaseDelay = TimeSpan.FromMilliseconds(1),
            MaxDelay = TimeSpan.FromMilliseconds(5),
        });

    private static EventEnvelope NewEvent() =>
        EventFactory.Create(EventType.TaskCreated, "app.producer",
            new System.Text.Json.Nodes.JsonObject { ["taskId"] = "t-1" });

    private async Task<IReadOnlyList<EventDeliveryFailure>> FailuresAsync() =>
        await _db.ReadAsync(conn => _events.ListDeliveryFailuresAsync(conn, Subscriber));

    [Fact]
    public async Task Failing_Subscriber_Is_Retried_Bounded_Then_Recorded()
    {
        var dispatcher = NewDispatcher(maxAttempts: 3);
        var attempts = 0;

        dispatcher.Subscribe("conn-1", new EventSubscription
        {
            ApplicationId = Subscriber,
            Deliver = _ =>
            {
                attempts++;
                throw new IOException("pipe broken");
            },
        });

        // 先入日志再推送——与真实调用路径一致（追加与派发是两步）
        var envelope = await _db.WriteAsync(ctx => _events.AppendAsync(ctx, NewEvent()));
        await dispatcher.PublishAsync(envelope);

        // 明确上限：正好 3 次，不多不少
        Assert.Equal(3, attempts);

        var failures = await FailuresAsync();
        var failure = Assert.Single(failures);
        Assert.Equal(envelope.EventId, failure.EventId);
        Assert.Equal(3, failure.Attempts);
        Assert.Contains("pipe broken", failure.LastError);

        // 事件本体仍在日志中：重连后按游标仍可取回
        var logged = await _db.ReadAsync(conn => _events.EventExistsAsync(conn, envelope.EventId));
        Assert.True(logged);
    }

    [Fact]
    public async Task Transient_Failure_Eventually_Delivers_And_Clears_Record()
    {
        var dispatcher = NewDispatcher(maxAttempts: 3);
        var attempts = 0;

        dispatcher.Subscribe("conn-1", new EventSubscription
        {
            ApplicationId = Subscriber,
            Deliver = _ =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new TimeoutException("temporary");
                }

                return Task.CompletedTask;
            },
        });

        var envelope = NewEvent();
        await dispatcher.PublishAsync(envelope);

        Assert.Equal(3, attempts);
        Assert.Empty(await FailuresAsync());
    }

    [Fact]
    public async Task Successful_Delivery_Clears_Previous_Failure_Record()
    {
        var dispatcher = NewDispatcher(maxAttempts: 1);
        var shouldFail = true;

        dispatcher.Subscribe("conn-1", new EventSubscription
        {
            ApplicationId = Subscriber,
            Deliver = _ =>
            {
                if (shouldFail)
                {
                    throw new IOException("offline");
                }

                return Task.CompletedTask;
            },
        });

        var envelope = NewEvent();
        await dispatcher.PublishAsync(envelope);
        Assert.Single(await FailuresAsync());

        // 应用重新上线后同一条事件再次推送成功 → 失败记录应被清除
        shouldFail = false;
        await dispatcher.PublishAsync(envelope);
        Assert.Empty(await FailuresAsync());
    }

    [Fact]
    public async Task Failure_Record_Is_Single_Row_Across_Repeats()
    {
        var dispatcher = NewDispatcher(maxAttempts: 2);

        dispatcher.Subscribe("conn-1", new EventSubscription
        {
            ApplicationId = Subscriber,
            Deliver = _ => throw new IOException("offline"),
        });

        var envelope = NewEvent();
        await dispatcher.PublishAsync(envelope);
        await dispatcher.PublishAsync(envelope);

        var failure = Assert.Single(await FailuresAsync());
        Assert.Equal(2, failure.Attempts); // 记的是最近一次投递的尝试次数，不是两行
        Assert.True(failure.LastFailedAt >= failure.FirstFailedAt);
    }

    [Fact]
    public async Task No_Subscribers_Produces_No_Failure_Record()
    {
        var dispatcher = NewDispatcher();

        await dispatcher.PublishAsync(NewEvent());

        Assert.Empty(await FailuresAsync());
    }
}
