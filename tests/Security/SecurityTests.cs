using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Security;
using WEN.Audio.Storage;

namespace Security;

/// <summary>
/// 安全测试：令牌边界、能力边界、注册表持久化。
/// 管道 ACL（PipeSecurity 限当前用户）需跨进程验证，列入手工验证项（见报告）。
/// </summary>
public class SecurityTests : IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;

    public SecurityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-sec-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
        _db.InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
        // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task Register_Issues_Unique_Tokens_And_Persists_Capabilities()
    {
        var registry = new ApplicationRegistry(_db);
        var s1 = await registry.RegisterAsync(new ApplicationRegistration
        {
            ApplicationId = "app.a", DisplayName = "A", Version = "1.0", Kind = ApplicationKind.SoundCleaner,
            Capabilities = [Capability.Scan, Capability.Organize],
        });
        var s2 = await registry.RegisterAsync(new ApplicationRegistration
        {
            ApplicationId = "app.b", DisplayName = "B", Version = "1.0", Kind = ApplicationKind.SoundLibrary,
            Capabilities = [Capability.Search],
        });

        Assert.NotEqual(s1.Token, s2.Token);
        Assert.True(s1.Token.Length >= 40);

        var stored = await _db.ReadAsync(conn => new ApplicationStore().ListAsync(conn));
        Assert.Equal(2, stored.Count);
    }

    [Fact]
    public async Task RequireSession_Rejects_Unknown_Token()
    {
        var registry = new ApplicationRegistry(_db);
        Assert.Null(registry.GetSession("bogus-token"));

        var ex = Assert.Throws<PlatformException>(() => registry.RequireSession(null));
        Assert.Equal(ErrorCodes.TokenInvalid, ex.Code);
    }

    [Fact]
    public void Authorize_Enforces_Capability_Table()
    {
        var readOnly = new ApplicationSession
        {
            Token = "t", ApplicationId = "app.ro", Kind = ApplicationKind.ThirdParty,
            Capabilities = [Capability.Search],
        };
        var organizer = new ApplicationSession
        {
            Token = "t2", ApplicationId = "app.org", Kind = ApplicationKind.SoundCleaner,
            Capabilities = [Capability.Organize],
        };

        // 读会话可以搜索
        AuthorizationService.Authorize(readOnly, Methods.SearchAssets);

        // 读会话不得创建任务
        var ex = Assert.Throws<PlatformException>(() => AuthorizationService.Authorize(readOnly, Methods.CreateTask));
        Assert.Equal(ErrorCodes.CapabilityDenied, ex.Code);

        // 整理者有 Organize ⇒ 可创建任务，但 SearchAssets 未授权（其能力集不含 Search）
        AuthorizationService.Authorize(organizer, Methods.CreateTask);
        var ex2 = Assert.Throws<PlatformException>(() => AuthorizationService.Authorize(organizer, Methods.SearchAssets));
        Assert.Equal(ErrorCodes.CapabilityDenied, ex2.Code);
    }

    [Fact]
    public void Authorize_Accepts_Declared_Universal_Capabilities()
    {
        var bus = new ApplicationSession
        {
            Token = "bus", ApplicationId = "wen.audio-bus.sec", Kind = ApplicationKind.AudioBus,
            Capabilities = [],
            CapabilityDeclarations =
            [
                new CapabilityDeclaration { Name = CapabilityNames.PublishEvent },
                new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
                new CapabilityDeclaration { Name = CapabilityNames.AudioDeviceControl },
            ],
            Domains = [new DomainDeclaration { Domain = PlatformDomains.AudioBus }],
        };

        // 声明式能力与 v1.0 枚举能力按“或”合并。
        AuthorizationService.Authorize(bus, Methods.PublishDomainEvent);
        AuthorizationService.Authorize(bus, Methods.CreateTask);

        var noDeclaration = new ApplicationSession
        {
            Token = "none", ApplicationId = "wen.audio-bus.sec.none", Kind = ApplicationKind.AudioBus,
            Capabilities = [],
        };
        var ex = Assert.Throws<PlatformException>(() =>
            AuthorizationService.Authorize(noDeclaration, Methods.PublishDomainEvent));
        Assert.Equal(ErrorCodes.CapabilityDenied, ex.Code);
    }

    [Fact]
    public void Anonymous_Methods_Escalate_Token_Check()
    {
        Assert.True(AuthorizationService.IsAnonymous(Methods.RegisterApplication));
        Assert.True(AuthorizationService.IsAnonymous(Methods.GetPlatformInfo));
        Assert.True(AuthorizationService.IsAnonymous(Methods.Ping));
        Assert.False(AuthorizationService.IsAnonymous(Methods.CreateAsset));
    }

    [Fact]
    public async Task HostRestart_Invalidates_Tokens()
    {
        var registry = new ApplicationRegistry(_db);
        var session = await registry.RegisterAsync(new ApplicationRegistration
        {
            ApplicationId = "app.restart", DisplayName = "R", Version = "1.0", Kind = ApplicationKind.Tool,
            Capabilities = [Capability.Search],
        });

        // 模拟 Host 重启：新注册表实例（令牌仅存内存，宪法 9.2）
        var registry2 = new ApplicationRegistry(_db);
        Assert.Null(registry2.GetSession(session.Token));
    }
}
