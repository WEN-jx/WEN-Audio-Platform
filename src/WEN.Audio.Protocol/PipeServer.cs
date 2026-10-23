using System.IO.Pipes;
using System.Text.Json;
using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Security;

namespace WEN.Audio.Protocol;

/// <summary>
/// 命名管道服务器：多连接、每连接串行读帧、写帧加锁；
/// PipeSecurity 限当前用户（内核层拒绝未授权进程）。
/// </summary>
public sealed class PipeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly ProtocolHandler _handler;
    private readonly EventDispatcher _dispatcher;
    private readonly Action<string>? _log;
    private readonly List<PipeConnection> _connections = [];
    private readonly Lock _connectionsLock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private int _connectionCounter;
    private Task? _listenLoop;

    public PipeServer(
        string pipeName,
        ProtocolHandler handler,
        EventDispatcher dispatcher,
        Action<string>? log = null)
    {
        _pipeName = pipeName;
        _handler = handler;
        _dispatcher = dispatcher;
        _log = log;
    }

    public string PipeName => _pipeName;

    public int ConnectionCount
    {
        get
        {
            lock (_connectionsLock)
            {
                return _connections.Count;
            }
        }
    }

    /// <summary>
    /// 启动监听循环。注意：不得返回监听循环任务本身——
    /// 调用方 await StartAsync 会一直等到监听循环结束（即停机），造成 Host 无法退出
    /// （RunAsync 永远到不了空闲循环和 finally 中的 StopAsync）。
    /// </summary>
    public Task StartAsync()
    {
        _listenLoop = ListenLoopAsync();
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        await _shutdown.CancelAsync();
        if (_listenLoop is not null)
        {
            try
            {
                await _listenLoop;
            }
            catch (OperationCanceledException)
            {
                // 预期：停机
            }
        }

        lock (_connectionsLock)
        {
            foreach (var connection in _connections.ToArray())
            {
                connection.Close();
            }

            _connections.Clear();
        }
    }

    private async Task ListenLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            NamedPipeServerStream? stream = null;
            try
            {
                stream = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                PipeSecurityConfig.Apply(stream, _log);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log?.Invoke($"[PipeServer] create failed: {ex.GetType().Name}: {ex.Message}");
                stream?.Dispose();
                await Task.Delay(500, _shutdown.Token);
                continue;
            }

            try
            {
                await stream.WaitForConnectionAsync(_shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                stream.Dispose();
                break;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"[PipeServer] wait failed: {ex.Message}");
                stream.Dispose();
                await Task.Delay(200, _shutdown.Token);
                continue;
            }

            var counter = Interlocked.Increment(ref _connectionCounter);
            var connection = new PipeConnection
            {
                ConnectionId = $"{Environment.ProcessId}-{counter}",
                Stream = stream,
            };
            lock (_connectionsLock)
            {
                _connections.Add(connection);
            }

            _ = Task.Run(() => HandleConnectionAsync(connection), CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(PipeConnection connection)
    {
        try
        {
            while (!connection.IsClosed && connection.Stream.IsConnected)
            {
                var frame = await Framing.ReadFrameAsync(connection.Stream, _shutdown.Token);
                if (frame is null)
                {
                    break;
                }

                JsonRpcRequest? request;
                try
                {
                    request = JsonSerializer.Deserialize<JsonRpcRequest>(frame, JsonDefaults.Wire);
                }
                catch (JsonException ex)
                {
                    await connection.SendResponseAsync(
                        JsonRpcResponse.Fail(null, ErrorCodes.ParseError, ex.Message), _shutdown.Token);
                    continue;
                }

                if (request is null || string.IsNullOrEmpty(request.Method))
                {
                    await connection.SendResponseAsync(
                        JsonRpcResponse.Fail(request?.Id, ErrorCodes.InvalidRequest, "Invalid request."), _shutdown.Token);
                    continue;
                }

                if (request.Id is null)
                {
                    // 客户端通知：暂不支持客户端→Host 通知
                    continue;
                }

                var response = await _handler.HandleAsync(request, connection, _shutdown.Token);
                await connection.SendResponseAsync(response, _shutdown.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // 停机
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[PipeServer] connection error: {ex.Message}");
        }
        finally
        {
            _dispatcher.Unsubscribe(connection.ConnectionId);
            lock (_connectionsLock)
            {
                _connections.Remove(connection);
            }

            connection.Close();
            _log?.Invoke($"[PipeServer] connection {connection.ConnectionId} closed (app={connection.ApplicationId ?? "-"})");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _shutdown.Dispose();
    }
}
