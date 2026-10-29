using System.IO.Pipes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Protocol;

/// <summary>管道连接常量。</summary>
public static class PipeNames
{
    /// <summary>管道名（含协议版本空间；大版本不兼容时启用新管道名并行监听）。</summary>
    public const string V1 = @"WEN.Audio.Platform.v1";

    /// <summary>Host 单实例 Mutex 名。</summary>
    public const string HostMutex = @"Local\WEN.Audio.Platform.Host";
}

/// <summary>
/// 单连接状态：读写串行化（每连接一个写锁），注册后绑定应用身份。
/// </summary>
public sealed class PipeConnection
{
    public required string ConnectionId { get; init; }
    public required NamedPipeServerStream Stream { get; init; }
    public readonly SemaphoreSlim WriteLock = new(1, 1);

    public string? ApplicationId { get; set; }

    /// <summary>本连接注册后拿到的会话令牌。连接关闭时据此回收会话，避免会话字典无限增长。</summary>
    public string? Token { get; set; }

    public bool IsSubscribed { get; set; }
    public bool IsClosed { get; set; }

    public async Task SendAsync(string json, CancellationToken ct)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            if (IsClosed)
            {
                return;
            }

            await Framing.WriteFrameAsync(Stream, json, ct);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task SendResponseAsync(JsonRpcResponse response, CancellationToken ct) =>
        await SendAsync(System.Text.Json.JsonSerializer.Serialize(response, JsonDefaults.Wire), ct);

    public void Close()
    {
        IsClosed = true;
        try
        {
            Stream.Dispose();
        }
        catch
        {
            // 关闭失败不影响状态标记
        }
    }
}
