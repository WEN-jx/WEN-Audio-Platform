using System.Diagnostics;
using System.Text.Json;
using WEN.Audio.Fixtures;

namespace TestRunner;

/// <summary>
/// 一键测试入口（宪法 10.6）：
///   TestRunner all    —— 启动 Host → 生成夹具 → MockLibrary→MockCleaner E2E → EventSimulator → ThirdPartyClient → 汇总报告
///   TestRunner unit   —— 运行全部 xUnit 测试项目
///   TestRunner perf   —— 运行性能基准（经 unit 测试中的 Performance 项目）
/// 输出：reports/test-run-report.md + 各工具 JSON 报告。
/// </summary>
public static class Program
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static string _reportDir = "reports";

    public static async Task<int> Main(string[] args)
    {
        var mode = args.Length > 0 ? args[0] : "all";
        _reportDir = Path.Combine(RepoRoot, "reports");
        Directory.CreateDirectory(_reportDir);

        return mode switch
        {
            "all" => await RunAllAsync(),
            "unit" => await RunDotNetTestsAsync(),
            "perf" => await RunDotNetTestsAsync("Performance"),
            _ => await RunAllAsync(),
        };
    }

    private static async Task<int> RunAllAsync()
    {
        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var testRoot = Path.Combine(Path.GetTempPath(), $"wen-platform-e2e-{stamp}");
        var hostDataDir = Path.Combine(testRoot, "platform-data");
        var fixtureRoot = Path.Combine(testRoot, "fixture-library");
        Directory.CreateDirectory(testRoot);

        var hostExe = Path.Combine(RepoRoot, "src", "WEN.Audio.Platform", "bin", "Debug", "net10.0-windows",
            "WEN.Audio.Platform.Host.exe");

        var results = new List<(string Tool, int ExitCode, string ReportPath)>();
        var fixtureAssetCount = 0;

        // 1. 启动 Host
        Console.WriteLine($"[runner] starting host (data={hostDataDir})");
        var hostProcess = StartHost(hostExe, hostDataDir);
        try
        {
            // 2. 生成夹具（宪法 10.3）
            var assets = FixtureLibrary.Generate(fixtureRoot);
            FixtureLibrary.WriteManifest(Path.Combine(fixtureRoot, "manifest.tsv"), assets);
            fixtureAssetCount = assets.Count;
            Console.WriteLine($"[runner] fixture library: {fixtureAssetCount} assets at {fixtureRoot}");

            var mockLibraryReport = Path.Combine(testRoot, "mock-library-report.json");
            var mockCleanerReport = Path.Combine(testRoot, "mock-cleaner-report.json");
            var simulatorReport = Path.Combine(testRoot, "event-simulator-report.json");
            var thirdPartyReport = Path.Combine(testRoot, "thirdparty-report.json");
            var audioBusReport = Path.Combine(testRoot, "mock-audio-bus-report.json");

            // 3. MockLibrary（扫描→确认→重命名→建任务→等待结果→验证）
            var libraryTask = RunToolAsync("MockLibrary.exe", $"--host=\"{hostExe}\" --root=\"{fixtureRoot}\" --report=\"{mockLibraryReport}\"");

            // 4. MockCleaner 并行轮询任务并执行
            var cleanerTask = RunToolAsync("MockCleaner.exe", $"--host=\"{hostExe}\" --report=\"{mockCleanerReport}\" --timeout=120");

            await Task.WhenAll(libraryTask, cleanerTask);
            results.Add(("MockLibrary", libraryTask.Result, mockLibraryReport));
            results.Add(("MockCleaner", cleanerTask.Result, mockCleanerReport));

            // 5. EventSimulator 场景
            var simExit = await RunToolAsync("EventSimulator.exe",
                $"--host=\"{hostExe}\" --scenario=all --report=\"{simulatorReport}\"");
            results.Add(("EventSimulator", simExit, simulatorReport));

            // 6. ThirdPartyClient
            var tpExit = await RunToolAsync("ThirdPartyClient.exe",
                $"--host=\"{hostExe}\" --search=door --report=\"{thirdPartyReport}\"");
            results.Add(("ThirdPartyClient", tpExit, thirdPartyReport));

            // 7. MockAudioBus：v1.1 通用接口（领域事件 + 领域任务，无 Sound Asset ID）
            var audioBusExit = await RunToolAsync("MockAudioBus.exe",
                $"--host=\"{hostExe}\" --report=\"{audioBusReport}\"");
            results.Add(("MockAudioBus", audioBusExit, audioBusReport));
        }
        finally
        {
            if (!hostProcess.HasExited)
            {
                hostProcess.Kill(entireProcessTree: true);
            }

            hostProcess.Dispose();
        }

        // 汇总
        var allOk = results.All(r => r.ExitCode == 0);
        var report = new List<string>
        {
            "# WEN Audio Platform 1.1 · 测试运行报告",
            "",
            $"- 运行时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}",
            $"- 测试根目录：{testRoot}",
            $"- 夹具规模：{fixtureAssetCount} 个合成 WAV",
            "",
            "| 工具 | 退出码 | 报告 |",
            "|---|---|---|",
        };
        foreach (var (tool, exit, path) in results)
        {
            report.Add($"| {tool} | {exit} | {Path.GetFileName(path)} |");
        }

        report.Add("");
        report.Add($"**总体结果：{(allOk ? "全部通过" : "存在失败")}**");
        var reportPath = Path.Combine(_reportDir, "test-run-report.md");
        await File.WriteAllLinesAsync(reportPath, report);

        foreach (var (tool, exit, path) in results)
        {
            if (File.Exists(path))
            {
                var dest = Path.Combine(_reportDir, $"{tool.ToLowerInvariant()}-report.json");
                File.Copy(path, dest, overwrite: true);
            }
        }

        Console.WriteLine($"[runner] report: {reportPath}");
        foreach (var line in report)
        {
            Console.WriteLine(line);
        }

        return allOk ? 0 : 1;
    }

    private static async Task<int> RunDotNetTestsAsync(string? projectFilter = null)
    {
        var target = projectFilter is null
            ? Path.Combine(RepoRoot, "WEN-Audio-Platform.slnx")
            : Path.Combine(RepoRoot, "tests", projectFilter, projectFilter + ".csproj");

        var psi = new ProcessStartInfo
        {
            FileName = @"C:\Program Files\dotnet\dotnet.exe",
            Arguments = $"test \"{target}\" --nologo",
            WorkingDirectory = RepoRoot,
            UseShellExecute = false,
        };
        psi.Environment["TEMP"] = @"E:\Temp";
        psi.Environment["TMP"] = @"E:\Temp";

        Console.WriteLine($"[runner] dotnet test {Path.GetFileName(target)}");
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start dotnet test");
        await process.WaitForExitAsync();

        var summaryPath = Path.Combine(_reportDir, "dotnet-test-summary.txt");
        await File.AppendAllTextAsync(summaryPath,
            $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm} {Path.GetFileName(target)} exit={process.ExitCode}{Environment.NewLine}");
        return process.ExitCode;
    }

    private static Process StartHost(string hostExe, string dataDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            Arguments = $"--data-dir=\"{dataDir}\" --idle-minutes=5 --verbose",
            UseShellExecute = false,
        };
        psi.Environment["TEMP"] = @"E:\Temp";
        psi.Environment["TMP"] = @"E:\Temp";
        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start host");
        Console.WriteLine($"[runner] host pid={process.Id}");
        Thread.Sleep(1500);
        return process;
    }

    private static async Task<int> RunToolAsync(string toolName, string toolArgs)
    {
        var toolDir = Path.Combine(RepoRoot, "tools", toolName.Replace(".exe", ""), "bin", "Debug", "net10.0");
        var exe = Path.Combine(toolDir, toolName);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = toolArgs,
            WorkingDirectory = RepoRoot,
            UseShellExecute = false,
        };
        psi.Environment["TEMP"] = @"E:\Temp";
        psi.Environment["TMP"] = @"E:\Temp";

        Console.WriteLine($"[runner] {toolName} {toolArgs}");
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"failed to start {toolName}");
        await process.WaitForExitAsync();
        Console.WriteLine($"[runner] {toolName} exit={process.ExitCode}");
        return process.ExitCode;
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "WEN-Audio-Platform.slnx")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return Directory.GetCurrentDirectory();
    }
}
