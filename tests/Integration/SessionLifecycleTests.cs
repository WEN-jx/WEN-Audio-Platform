using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 连接与会话生命周期：连接关闭必须回收令牌，事件订阅必须注册在自己的连接上。
/// 这两点此前都不成立——注册表只增不减，订阅还会在主管道上多注册一个孤儿会话。
/// 断言按"本测试自己的令牌/应用 ID"取值，不依赖全局会话计数（其他测试的回收是异步的）。
/// </summary>
[Collection("Integration")]
public class SessionLifecycleTests
{
    private readonly IntegrationHostFixture _fixture;

    public SessionLifecycleTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId) => new()
    {
        ApplicationId = appId,
        DisplayName = appId,
        Version = "1.0.0",
        Kind = ApplicationKind.ThirdParty,
        Capabilities = [Capability.Search, Capability.Resolve],
        CapabilityDeclarations = [new CapabilityDeclaration { Name = CapabilityNames.PublishEvent }],
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    private int SessionsOf(string applicationId) =>
        _fixture.Host.Registry.ActiveSessions.Count(s => s.ApplicationId == applicationId);

    [Fact]
    public async Task Connect_Disconnect_Removes_Token()
    {
        var appId = $"test.leak-{Guid.CreateVersion7():N}";
        var registry = _fixture.Host.Registry;

        var client = new PlatformClient(Options(appId));
        await client.ConnectAsync();

        var token = client.Token;
        Assert.False(string.IsNullOrEmpty(token));
        Assert.NotNull(registry.GetSession(token));
        Assert.Equal(1, SessionsOf(appId));

        await client.DisposeAsync();

        // 连接关闭由 Host 的读循环感知，需要给一点时间
        await WaitUntilAsync(() => registry.GetSession(token) is null, TimeSpan.FromSeconds(5));
        Assert.Null(registry.GetSession(token));
        Assert.Equal(0, SessionsOf(appId));
    }

    [Fact]
    public async Task Subscribe_Uses_Event_Connection_And_Leaves_No_Orphan_Session()
    {
        var appId = $"test.sub-{Guid.CreateVersion7():N}";
        var probeName = $"session.lifecycle.probe-{Guid.CreateVersion7():N}";
        var received = new TaskCompletionSource<EventEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);

        var client = new PlatformClient(Options(appId));
        try
        {
            await client.ConnectAsync();
            Assert.Equal(1, SessionsOf(appId));

            // 共享 Host 上还有别的事件在流，只认自己发的那条
            await client.SubscribeEventsAsync(envelope =>
            {
                if (envelope.EventName == probeName)
                {
                    received.TrySetResult(envelope);
                }

                return Task.CompletedTask;
            });

            // 主连接 + 事件连接各一份会话；修复前会在主管道上再多注册一份孤儿会话（共 3 份）
            Assert.Equal(2, SessionsOf(appId));

            await client.PublishDomainEventAsync(new DomainEventPublishRequest
            {
                Domain = "test",
                EventName = probeName,
                Payload = new System.Text.Json.Nodes.JsonObject { ["probe"] = true },
            });

            var delivered = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(received.Task, delivered);
            Assert.Equal(probeName, (await received.Task).EventName);
        }
        finally
        {
            await client.DisposeAsync();
        }

        // 两份会话都必须回收；孤儿会话会永远留着
        await WaitUntilAsync(() => SessionsOf(appId) == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, SessionsOf(appId));
    }
}
