using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Platform;
using WEN.Audio.Protocol;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>进程内 Host 夹具：真实命名管道 + 真实 SQLite + 真实 SDK 客户端。</summary>
public sealed class IntegrationHostFixture : IAsyncLifetime
{
    private readonly string _dataDir;
    private HostApplication? _host;
    private CancellationTokenSource? _cts;
    private Task? _runTask;

    public IntegrationHostFixture()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"wen-int-{Guid.CreateVersion7():N}");
    }

    public string DataDir => _dataDir;

    /// <summary>进程内 Host，供测试直接观察会话/连接状态。</summary>
    public HostApplication Host => _host ?? throw new InvalidOperationException("Host not started.");

    public async Task InitializeAsync()
    {
        _host = new HostApplication(new HostOptions { DataDirectory = _dataDir, IdleMinutes = 60 });

        // 单实例 Mutex 已被其他 Host（本进程或残留进程）持有时快速失败，
        // 而不是把异常拖到 teardown 变成"Collection Cleanup Failure"。
        if (!_host.AcquiredInstance)
        {
            throw new InvalidOperationException(
                "Host single-instance mutex is already held (stale host process?). " +
                "Kill leftover testhost/WEN.Audio.Platform.Host processes and retry.");
        }

        _cts = new CancellationTokenSource();
        _runTask = Task.Run(() => _host.RunAsync(_cts.Token));
        // 等待管道就绪
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var probe = new System.IO.Pipes.NamedPipeClientStream(".", PipeNames.V1,
                    System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                await probe.ConnectAsync(300);
                return;
            }
            catch
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException("host pipe did not become ready");
    }

    public async Task DisposeAsync()
    {
        _cts?.Cancel();
        if (_runTask is not null)
        {
            try
            {
                await _runTask;
            }
            catch (OperationCanceledException)
            {
                // 预期：停机
            }
            catch (Exception ex)
            {
                // 停机期异常（含单实例冲突）不得伪装成测试失败；已由 InitializeAsync 快速失败覆盖
                Console.WriteLine($"[IntegrationHostFixture] host run ended with: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _cts?.Dispose();
        try
        {
            // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
            // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            Directory.Delete(_dataDir, recursive: true);
        }
        catch
        {
        }
    }
}

[CollectionDefinition("Integration")]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationHostFixture>;
