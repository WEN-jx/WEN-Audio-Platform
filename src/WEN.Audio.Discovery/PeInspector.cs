using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace WEN.Audio.Discovery;

/// <summary>PE 二进制的基本事实（架构、是否为有效 PE、内嵌版本资源）。</summary>
public sealed record PeFacts
{
    public required bool IsValidPe { get; init; }

    public required string Machine { get; init; }

    /// <summary>
    /// 是否为控制台程序。GUI 程序绝不能拿来做 `--version` 探测——
    /// 它可能无视参数直接弹窗，在用户屏幕上留下痕迹。
    /// </summary>
    public required bool IsConsoleApp { get; init; }

    /// <summary>与本机架构是否一致（决定"理论上能不能加载"）。</summary>
    public required bool MatchesHost { get; init; }

    public string? ProductName { get; init; }

    public string? CompanyName { get; init; }

    public string? FileDescription { get; init; }

    public string? FileVersion { get; init; }

    public string? ProductVersion { get; init; }

    public string? OriginalFilename { get; init; }

    public long SizeBytes { get; init; }

    public DateTimeOffset? LastWriteTime { get; init; }
}

/// <summary>
/// PE 检查器。只读文件头与资源：
/// 1. 不加载、不执行、不解析导入表后调用任何东西——"能读"和"能跑"是两件事，
///    本类只回答"这个文件是什么"，不回答"这个文件能不能用"；
/// 2. 架构判定用于兼容性标注，不用于宣称"可加载"。
/// </summary>
public static class PeInspector
{
    public static PeFacts Inspect(string path)
    {
        var empty = new PeFacts { IsValidPe = false, Machine = "unknown", MatchesHost = false, IsConsoleApp = false };

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                return empty;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return empty;
        }

        var size = info.Length;
        var lastWrite = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);

        string machine;
        var valid = false;
        var console = false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new PEReader(stream);
            console = reader.PEHeaders.PEHeader?.Subsystem
                      == System.Reflection.PortableExecutable.Subsystem.WindowsCui;
            machine = reader.PEHeaders.CoffHeader.Machine switch
            {
                System.Reflection.PortableExecutable.Machine.Amd64 => "x86-64",
                System.Reflection.PortableExecutable.Machine.I386 => "x86",
                System.Reflection.PortableExecutable.Machine.Arm64 => "arm64",
                System.Reflection.PortableExecutable.Machine.Arm => "arm",
                var other => other.ToString(),
            };
            valid = true;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // 不是 PE（比如文本文件改了扩展名）——如实返回，不猜。
            return empty with { SizeBytes = size, LastWriteTime = lastWrite };
        }

        string? productName = null, company = null, description = null, fileVersion = null, productVersion = null, originalName = null;
        try
        {
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            productName = Clean(version.ProductName);
            company = Clean(version.CompanyName);
            description = Clean(version.FileDescription);
            fileVersion = Clean(version.FileVersion);
            productVersion = Clean(version.ProductVersion);
            originalName = Clean(version.OriginalFilename);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 没有版本资源是常态（很多开源插件不写），不影响其它结论。
        }

        var hostMachine = Environment.Is64BitOperatingSystem ? "x86-64" : "x86";
        return new PeFacts
        {
            IsValidPe = valid,
            Machine = machine,
            IsConsoleApp = console,
            MatchesHost = valid && (machine == hostMachine || (hostMachine == "x86-64" && machine == "x86")),
            ProductName = productName,
            CompanyName = company,
            FileDescription = description,
            FileVersion = fileVersion,
            ProductVersion = productVersion,
            OriginalFilename = originalName,
            SizeBytes = size,
            LastWriteTime = lastWrite,
        };

        static string? Clean(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>
    /// 二进制里是否出现某段 ASCII 标记（VST2 用 "VSTPluginMain" 判定，见 Vst2Scanner）。
    /// 只读有限字节，不扫描整个大文件——插件 DLL 可能几十 MB，
    /// 导出名一定在导出表里，而导出表在文件前部。
    /// </summary>
    public static bool ContainsAsciiMarker(string path, string marker, int maxBytes = 4 * 1024 * 1024)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[Math.Min(maxBytes, (int)Math.Min(stream.Length, maxBytes))];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                return false;
            }

            var needle = Encoding.ASCII.GetBytes(marker);
            var span = buffer.AsSpan(0, read);
            return span.IndexOf(needle) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 内容签名：文件内容 SHA-256 的前 8 字节（16 位十六进制）。
    /// 用途是识别"同款插件的两份拷贝"，不是安全校验，因此只取前缀以控制大文件开销。
    /// </summary>
    public static string? ContentSignature(string path, long maxBytes = 64L * 1024 * 1024)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = SHA256.Create();
            var buffer = new byte[81_920];
            long remaining = Math.Min(info.Length, maxBytes);
            while (remaining > 0)
            {
                var want = (int)Math.Min(buffer.Length, remaining);
                var read = stream.Read(buffer, 0, want);
                if (read <= 0)
                {
                    break;
                }

                sha.TransformBlock(buffer, 0, read, null, 0);
                remaining -= read;
            }

            sha.TransformFinalBlock([], 0, 0);
            return Convert.ToHexString(sha.Hash!, 0, 8).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
