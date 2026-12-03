using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 命令行工具扫描器。
///
/// 范围：PATH 里的 .exe，但**排除 Windows 目录**——
/// System32 下有几百个可执行文件，它们不是"用户生态里的工具"，
/// 全登记会让说明书失去意义。
///
/// 探测：默认不执行任何程序。只有调用方显式允许（AllowProcessProbe）时，
/// 才会用 3 秒超时跑一次 `--version`，并按结果把等级提到"可调用"。
/// 这是"能启动"与"能参数化调用"的区别，不能混为一谈。
/// </summary>
public sealed class CliToolScanner : IToolScanner, IIncrementalScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.CliTool];

    public string Name => "cli";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context)
    {
        // PATH 变化才需要重扫；PATH 不变时目录内容再变也进不了 PATH，与本扫描器无关。
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        yield return ("cli@path", ScanSignature.ForText(path + "|" + string.Join(';', context.Options.ExtraRoots)));
    }

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        if (!context.Options.ScanPath && context.Options.ExtraRoots.Count == 0)
        {
            return Task.FromResult(new ScanOutcome());
        }

        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var fromPath = context.Options.ScanPath
            ? (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p.Length > 2 && !p.Contains('%'))
                .Where(p => !p.StartsWith(windowsDirectory, StringComparison.OrdinalIgnoreCase))
            : [];

        var pathEntries = fromPath
            .Concat(context.Options.ExtraRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var skippedBulk = 0;

        foreach (var directory in pathEntries)
        {
            if (!SafeDirectoryExists(directory))
            {
                continue;
            }

            if (IsBulkToolchainDirectory(directory))
            {
                skippedBulk += CountExecutables(directory);
                continue;
            }

            foreach (var exe in SafeExecutables(directory, context.Options.MaxEntriesPerDirectory, errors))
            {
                if (context.Cancellation.IsCancellationRequested)
                {
                    return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
                }

                var fileName = Path.GetFileName(exe);
                var toolId = ToolIdentity.ForCli(fileName);
                if (tools.ContainsKey(toolId))
                {
                    continue;
                }

                var record = Build(exe, fileName, context, errors);
                tools[toolId] = record;
            }
        }

        if (skippedBulk > 0)
        {
            errors.Add($"note: skipped {skippedBulk} executable(s) under toolchain directories " +
                       "(usr/bin, mingw64, Visual Studio, Windows Kits, Android SDK, node_modules)");
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    /// <summary>
    /// 批量工具链目录：一个 SDK 自带几百个 exe（Git Bash 的 coreutils、VS 的编译器工具集、
    /// Android 的 build-tools）。它们不是用户生态里"可被编排的能力"，
    /// 全登记会让说明书变成文件清单——这正是要避免的"发现软件 ≠ 发现能力"。
    /// 需要时把它们加进 ExtraRoots 定向扫描即可。
    /// </summary>
    internal static bool IsBulkToolchainDirectory(string directory)
    {
        string[] segments =
        [
            @"\usr\bin", @"\mingw64\bin", @"\mingw32\bin",
            @"\microsoft visual studio\", @"\windows kits\",
            @"\android\sdk\", @"\android\build-tools\",
            @"\node_modules\", @"\.nuget\", @"\windowsapps\",
        ];

        var normalized = "\\" + directory.Replace('/', '\\').Trim('\\') + "\\";
        return segments.Any(segment => normalized.Contains(segment, StringComparison.OrdinalIgnoreCase));
    }

    private static int CountExecutables(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.exe").Take(5000).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static ToolRecord Build(string exe, string fileName, ScanContext context, List<string> errors)
    {
        var facts = PeInspector.Inspect(exe);

        // CLI 的名字用文件名（就是用户实际敲的那个词），不用 FileDescription：
        // Git 自带的九个 exe 描述全是 "Git for Windows"，按描述命名会变成九行同名记录。
        var name = Path.GetFileNameWithoutExtension(fileName);
        var version = FirstNonEmpty(facts.FileVersion, facts.ProductVersion);
        var vendor = FirstNonEmpty(facts.CompanyName);

        // GUI 程序不探测：它可能无视 --version 直接弹窗，把用户屏幕当实验场。
        var probe = context.AllowProcessProbe && facts.IsConsoleApp
            ? CliProbe.Probe(exe)
            : null;

        var level = probe?.Level ?? VerificationLevel.Identified;
        var note = probe?.Note ?? (context.AllowProcessProbe
            ? "GUI 程序，跳过命令行探测（避免误启动窗口）。"
            : "仅读取文件版本资源，未执行探测（AllowProcessProbe=false）。");

        var stability = probe?.Stability
                        ?? (facts.IsConsoleApp ? AutomationStability.Unknown : AutomationStability.Absent);

        var capabilities = new List<ToolCapability>
        {
            new()
            {
                CapabilityId = "run",
                Name = "命令行调用",
                Description = "以命令行方式运行该工具。",
                Category = "operation",
                Inputs =
                [
                    new ToolParameter { Name = "args", Type = "string", Required = false, Description = "命令行参数" },
                ],
                Outputs = ["stdout", "exitCode"],
                Invocation = InvocationKind.CommandLine,
                InvocationHint = exe,
                Level = level,
                Risk = RiskLevel.Normal,
                Limitation = "参数语义与副作用未逐项验证，调用前应确认该工具的具体用法。",
                Supports = probe?.AcceptsVersion == true
                    ? ["以命令行参数运行", "查询版本"]
                    : ["以命令行方式运行"],
                DoesNotSupport = probe?.AcceptsHelp == false
                    ? ["未确认提供 --help 用法说明"]
                    : [],
                ExternalDependencies = ["console"],
                Stability = stability,
            },
        };

        return new ToolRecord
        {
            ToolId = ToolIdentity.ForCli(fileName),
            Name = name,
            Kind = ToolKind.CliTool,
            Version = version,
            Vendor = vendor,
            InstallPath = Path.GetDirectoryName(exe),
            ExecutablePath = exe,
            Description = facts.FileDescription,
            Locations =
            [
                new ToolLocation
                {
                    Path = exe,
                    Form = "exe",
                    Exists = true,
                    SizeBytes = facts.SizeBytes,
                    Source = "path-scan",
                    LastSeenAt = DateTimeOffset.UtcNow,
                },
            ],
            Capabilities = capabilities,
            Compatibility = facts.IsValidPe ? [$"binary:{facts.Machine}", "platform:windows"] : ["platform:windows"],
            State = ToolState.Active,
            Level = level,
            Risk = RiskLevel.Normal,
            Limitations = facts.IsValidPe ? [] : ["文件不是有效 PE，可能已损坏或只是占位。"],
            FirstSeenAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            LastVerifiedAt = level >= VerificationLevel.Invocable ? DateTimeOffset.UtcNow : null,
            LastVerificationNote = note,
            Tags = probe?.AcceptsVersion == true ? ["cli", "scriptable"] : ["cli"],
            Evidence = new JsonObject
            {
                ["binaryArchitecture"] = facts.Machine,
                ["probe"] = context.AllowProcessProbe,
                ["probeVersion"] = probe?.VersionText,
                ["probeHelp"] = probe?.HelpSummary,
                ["acceptsVersionFlag"] = probe?.AcceptsVersion,
                ["acceptsHelpFlag"] = probe?.AcceptsHelp,
            },
        };
    }

    private static IEnumerable<string> SafeExecutables(string directory, int limit, List<string> errors)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.exe")
                .Take(limit)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errors.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
