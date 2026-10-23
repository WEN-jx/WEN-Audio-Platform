using System.Buffers;
using System.Text;
using System.Text.Json;
using WEN.Audio.Contracts;

namespace WEN.Audio.Protocol;

/// <summary>
/// 帧协议：每帧一行 UTF-8 JSON + '\n'（ADR-004）。
/// 最大帧 16 MiB，防畸形输入。
/// </summary>
public static class Framing
{
    public const int MaxFrameBytes = 16 * 1024 * 1024;
    private const byte Newline = (byte)'\n';

    public static async Task<string?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0)
            {
                // 流关闭：缓冲区内有残留按不完整帧处理
                return buffer.WrittenCount > 0 ? null : null;
            }

            for (var i = 0; i < read; i++)
            {
                if (chunk[i] == Newline)
                {
                    var frameBytes = buffer.WrittenSpan.ToArray();
                    // 丢弃换行后的残留（协议错误：一帧多行）——从下一行重新同步
                    if (frameBytes.Length == 0)
                    {
                        continue;
                    }

                    return Encoding.UTF8.GetString(frameBytes);
                }

                buffer.Write(chunk.AsSpan(i, 1));
            }

            if (buffer.WrittenCount > MaxFrameBytes)
            {
                throw new InvalidDataException($"Frame exceeds {MaxFrameBytes} bytes.");
            }
        }
    }

    public static async Task WriteFrameAsync(Stream stream, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length + 1 > MaxFrameBytes)
        {
            throw new InvalidDataException($"Frame exceeds {MaxFrameBytes} bytes.");
        }

        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0);
        frame[^1] = Newline;
        await stream.WriteAsync(frame, ct);
        await stream.FlushAsync(ct);
    }
}
