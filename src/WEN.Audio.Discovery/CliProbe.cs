using System.Diagnostics;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>一次 CLI 探测的结论。</summary>
internal sealed record CliProbeResult
{
    public required VerificationLevel Level { get; init; }

    public required string Note { get; init; }

    /// <summary>`--version` 的首行输出。</summary>
    public string? VersionText { get; init; }

    /// <summary>`--help` 的首行输出（给 Agent 的最短"怎么用"线索）。</summary>
    public string? HelpSummary { get; init; }

    public bool AcceptsVersion { get; init; }

    public bool AcceptsHelp { get; init; }

    public AutomationStability Stability { get; init; } = AutomationStability.Unknown;
}

/// <summary>
/// 命令行探测：跑 `--version` 与 `--help`，按结果判断"能不能非交互调用"。
///
/// 这是本次实现里**唯一**会真正启动本机程序的动作，因此有四重约束：
/// 1. 只在调用方显式允许时执行（AllowProcessProbe）；
/// 2. 每次 3 秒超时，超时即杀进程树，不留后台进程；
/// 3. 不经过 shell（UseShellExecute=false），参数固定，不接受外部拼接；
/// 4. 只对控制台程序执行——GUI 程序可能无视参数直接弹窗。
///
/// 结论保守：拿不到版本输出就不升等级。很多 GUI 程序对 `--version` 直接弹窗口，
/// 那恰好证明它不是可脚本化的 CLI，这本身就是有价值的结论。
/// </summary>
internal static class CliProbe
{
    private const int TimeoutMs = 3000;

    public static CliProbeResult Probe(string executablePath)
    {
        var version = Run(executablePath, "--version");
        var help = Run(executablePath, "--help");

        if (version.TimedOut && help.TimedOut)
        {
            return new CliProbeResult
            {
                Level = VerificationLevel.Identified,
                Note = "`--version` 与 `--help` 均 3 秒内未返回，判定为不可脚本化调用。",
                Stability = AutomationStability.Unstable,
            };
        }

        var hasVersion = version.ExitCode == 0 && !string.IsNullOrWhiteSpace(version.FirstLine);
        var hasHelp = help.ExitCode == 0 && !string.IsNullOrWhiteSpace(help.FirstLine);

        if (hasVersion)
        {
            // 两个探测都成功且有输出，才算"自动化接口稳定"。
            var stability = hasHelp ? AutomationStability.Stable : AutomationStability.Unknown;

            return new CliProbeResult
            {
                Level = VerificationLevel.Invocable,
                Note = $"`--version` 成功返回：{Truncate(version.FirstLine!, 120)}" +
                       (hasHelp ? "；`--help` 亦有输出" : "；`--help` 无输出"),
                VersionText = Truncate(version.FirstLine!, 200),
                HelpSummary = hasHelp ? Truncate(help.FirstLine!, 200) : null,
                AcceptsVersion = true,
                AcceptsHelp = hasHelp,
                Stability = stability,
            };
        }

        return new CliProbeResult
        {
            Level = VerificationLevel.Identified,
            Note = $"`--version` 退出码 {version.ExitCode}，未取得版本输出" +
                   (hasHelp ? "；`--help` 有输出，说明可能只支持帮助参数。" : "。"),
            HelpSummary = hasHelp ? Truncate(help.FirstLine!, 200) : null,
            AcceptsHelp = hasHelp,
            Stability = AutomationStability.Unstable,
        };
    }

    private static (int ExitCode, string? FirstLine, bool TimedOut) Run(string executablePath, string argument)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executablePath, argument)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            if (!process.Start())
            {
                return (-1, null, false);
            }

            // 关掉 stdin：有些工具会等输入，喂空比让它挂着好。
            try
            {
                process.StandardInput.Close();
            }
            catch (InvalidOperationException)
            {
                // 已退出
            }

            if (!process.WaitForExit(TimeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // 已自行退出
                }

                return (-1, null, true);
            }

            var output = (process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd()).Trim();
            var firstLine = output.Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0);

            return (process.ExitCode, firstLine, false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (-1, null, false);
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
