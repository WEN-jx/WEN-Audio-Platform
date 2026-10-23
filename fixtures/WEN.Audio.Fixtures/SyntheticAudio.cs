using System.Security.Cryptography;
using System.Text;
using WEN.Audio.Contracts;

namespace WEN.Audio.Fixtures;

/// <summary>
/// 合成 WAV 生成器（44 字节头 PCM）。用于互操作测试夹具：
/// 绝不接触用户真实音效库（宪法 1.5）。
/// </summary>
public static class SyntheticAudio
{
    public static void WriteWav(string path, int sampleRate, int bits, int channels, double seconds, string? seedContent = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var dataBytes = BuildPcm(sampleRate, bits, channels, seconds, seedContent);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        var byteRate = sampleRate * channels * bits / 8;
        var blockAlign = (short)(channels * bits / 8);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write((short)bits);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes.Length);
        writer.Write(dataBytes);
    }

    private static byte[] BuildPcm(int sampleRate, int bits, int channels, double seconds, string? seed)
    {
        var samples = (int)(sampleRate * seconds);
        var bytesPerSample = bits / 8;
        var buffer = new byte[samples * channels * bytesPerSample];
        var seedBytes = seed is null ? null : Encoding.UTF8.GetBytes(seed);

        for (var i = 0; i < samples; i++)
        {
            var value = bits switch
            {
                16 => (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 3000 + (seedBytes is null ? i % 97 : seedBytes[i % seedBytes.Length] - 128)),
                8 => (byte)(128 + (seedBytes is null ? i % 61 : seedBytes[i % seedBytes.Length] % 61)),
                24 => (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 3000),
                _ => 0,
            };

            if (bits == 16 || bits == 24)
            {
                for (var c = 0; c < channels; c++)
                {
                    var offset = (i * channels + c) * bytesPerSample;
                    buffer[offset] = (byte)(value & 0xFF);
                    buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
                    if (bits == 24)
                    {
                        buffer[offset + 2] = 0;
                    }
                }
            }
            else if (bits == 8)
            {
                for (var c = 0; c < channels; c++)
                {
                    buffer[i * channels + c] = (byte)value;
                }
            }
        }

        return buffer;
    }

    public static string Sha256OfFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>测试夹具库生成器：按场景输出带预期结果的资产清单。</summary>
public sealed record FixtureAsset
{
    public required string FileName { get; init; }
    public required string Path { get; init; }
    public required string Sha256 { get; init; }
    public int SampleRate { get; init; }
    public int Bits { get; init; }
    public int Channels { get; init; }
}

public static class FixtureLibrary
{
    /// <summary>
    /// 生成覆盖宪法 10.3 全部案例的合成音效库：
    /// 普通/多声道/不同采样率/位深/同内容不同名/同内容不同路径/同名不同内容。
    /// </summary>
    public static IReadOnlyList<FixtureAsset> Generate(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);
        var assets = new List<FixtureAsset>();

        void Add(string relativePath, int rate, int bits, int channels, double seconds, string? seed = null)
        {
            var path = Path.Combine(rootDirectory, relativePath);
            SyntheticAudio.WriteWav(path, rate, bits, channels, seconds, seed);
            assets.Add(new FixtureAsset
            {
                FileName = Path.GetFileName(path),
                Path = path,
                Sha256 = SyntheticAudio.Sha256OfFile(path),
                SampleRate = rate,
                Bits = bits,
                Channels = channels,
            });
        }

        // 普通素材
        Add("door-close.wav", 44100, 16, 1, 0.2);
        Add("ambient-rain.wav", 44100, 16, 2, 0.5);
        Add("footstep-stone.wav", 48000, 24, 2, 0.3);

        // 不同采样率/位深/声道
        Add("lowquality-8bit.wav", 22050, 8, 1, 0.2);
        Add("surround-6ch.wav", 48000, 16, 6, 0.3);

        // 相同内容不同文件名/不同路径（Content ID 相同，Asset ID 不同）
        Add("dup/a-copy.wav", 44100, 16, 1, 0.2, seed: "same-content");
        Add("b-copy.wav", 44100, 16, 1, 0.2, seed: "same-content");

        // 文件名相同但内容不同
        Add("same-name-a/identical-name.wav", 44100, 16, 1, 0.2, seed: "content-a");
        Add("same-name-b/identical-name.wav", 44100, 16, 1, 0.2, seed: "content-b");

        return assets;
    }

    /// <summary>写入夹具清单（含预期结果）。</summary>
    public static void WriteManifest(string manifestPath, IReadOnlyList<FixtureAsset> assets)
    {
        var lines = assets.Select(a =>
            $"{a.FileName}\t{a.Sha256}\t{a.SampleRate}\t{a.Bits}\t{a.Channels}");
        File.WriteAllLines(manifestPath, lines);
    }
}
