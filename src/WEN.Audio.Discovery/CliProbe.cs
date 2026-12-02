using System.Diagnostics;

namespace WEN.Audio.Discovery;

/// <summary>
/// 命令行探测：跑一次 `--version`，按结果判断"能不能非交互调用"。
///
/// 这是本次实现里**唯一**会真正启动本机程序的动作，因此有三重约束：
/// 1. 只在调用方显式允许时执行（DiscoveryRequest.AllowProcessProbe / VerifyTools.allowProcessProbe）；
/// 2. 3 秒超时，超时即杀进程树，不留后台进程；
/// 3. 不经过 shell（UseShellExecute=false），参数只追加 `--version`，不接受外部拼接。
///
/// 结论保守：拿不到版本输出就不升等级。很多 GUI 程序对 `--version` 直接弹窗口，
/// 那恰好证明它不是可脚本化的 CLI，这本身就是有价值的结论。
/// </summary>
internal static class CliProbe
{
    public static (Contracts.VerificationLevel Level, string Note) Probe(string executablePath)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executablePath, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            if (!process.Start())
            {
                return (Contracts.VerificationLevel.Identified, "进程无法启动。");
            }

            if (!process.WaitForExit(3000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // 已自行退出
                }

                return (Contracts.VerificationLevel.Identified,
                    "`--version` 3 秒内未返回，判定为不可脚本化调用。");
            }

            var output = (process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd()).Trim();
            var firstLine = output.Split('\n').FirstOrDefault()?.Trim();

            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(firstLine))
            {
                return (Contracts.VerificationLevel.Invocable,
                    $"`--version` 成功返回：{Truncate(firstLine, 120)}");
            }

            return (Contracts.VerificationLevel.Identified,
                $"`--version` 退出码 {process.ExitCode}，未取得版本输出。");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (Contracts.VerificationLevel.Identified, $"探测失败：{ex.GetType().Name}。");
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
