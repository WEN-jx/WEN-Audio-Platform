using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Protocol;
using WEN.Audio.Security;
using WEN.Audio.Storage;
using WEN.Audio.Tasks;

namespace WEN.Audio.Platform;

/// <summary>Host 配置。</summary>
public sealed class HostOptions
{
    public string? DataDirectory { get; init; }
    public int IdleMinutes { get; init; } = 5;
    public bool VerboseLog { get; init; }
}

/// <summary>
/// WEN Audio Platform Host：组装存储/安全/事件/任务/协议并驱动生命周期。
/// 单实例（Local Mutex）；空闲自动退出（ADR-009）。
/// </summary>
public sealed class HostApplication : IAsyncDisposable
{
    private readonly HostOptions _options;
    private readonly PlatformDatabase _database;
    private readonly ApplicationRegistry _registry;
    private readonly EventDispatcher _dispatcher;
    private readonly PlatformServices _services;
    private readonly TaskManager _taskManager;
    private readonly ProtocolHandler _handler;
    private readonly PipeServer _pipeServer;
    private readonly Mutex _instanceMutex;
    private readonly Action<string> _log;
    private bool _hasInstance;

    public HostApplication(HostOptions options)
    {
        _options = options;
        _log = options.VerboseLog ? Console.WriteLine : _ => { };

        var storageOptions = options.DataDirectory is null
            ? StorageOptions.Default()
            : StorageOptions.ForDirectory(options.DataDirectory);

        _database = new PlatformDatabase(storageOptions);
        _registry = new ApplicationRegistry(_database);
        _dispatcher = new EventDispatcher(_database);
        _services = new PlatformServices(_database, _registry, _dispatcher);
        // 单一来源：产品版本就是 ProtocolVersions.Host。
        // 之前取程序集版本，导致注册时回报 1.4.0.0 而生态登记写 2.0.0——
        // 同一个产品在两个地方有两个版本号，对接方无法判断哪个是真的。
        _services.HostVersion = ProtocolVersions.Host;
        _taskManager = new TaskManager(_database, _dispatcher);
        _handler = new ProtocolHandler(_services, _registry, _taskManager, _dispatcher);
        _pipeServer = new PipeServer(PipeNames.V1, _handler, _log);
        _instanceMutex = new Mutex(true, PipeNames.HostMutex, out _hasInstance);
    }

    public bool AcquiredInstance => _hasInstance;

    public PlatformDatabase Database => _database;

    /// <summary>会话注册表，仅用于测试观察连接回收（生产代码不应依赖）。</summary>
    public ApplicationRegistry Registry => _registry;

    public async Task RunAsync(CancellationToken ct)
    {
        if (!_hasInstance)
        {
            throw new InvalidOperationException("Another host instance is already running.");
        }

        await _database.InitializeAsync(ct);
        await _pipeServer.StartAsync();
        _log($"[Host] listening on \\\\.\\pipe\\{PipeNames.V1}; data={_database.Options.DataDirectory}");

        var idleLimit = TimeSpan.FromMinutes(Math.Max(1, _options.IdleMinutes));
        var idleStart = DateTimeOffset.UtcNow;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct);

                var connections = _pipeServer.ConnectionCount;
                if (connections > 0)
                {
                    idleStart = DateTimeOffset.UtcNow;
                    continue;
                }

                // 无连接且无待分发事件超出空闲时长 → 退出
                var pending = await _database.ReadAsync(conn => _dispatcher.GetMissedAllAsync(conn));
                if (pending == 0 && DateTimeOffset.UtcNow - idleStart > idleLimit)
                {
                    _log("[Host] idle timeout reached; exiting.");
                    break;
                }

                if (pending > 0)
                {
                    idleStart = DateTimeOffset.UtcNow;
                }
            }
        }
        finally
        {
            await _pipeServer.StopAsync();
            _log("[Host] stopped.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _pipeServer.DisposeAsync();
        await _database.DisposeAsync();
        _instanceMutex.Dispose();
    }
}
