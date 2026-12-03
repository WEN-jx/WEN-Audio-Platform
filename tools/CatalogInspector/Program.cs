using System.Text;
using System.Text.Json;
using WEN.Audio.Contracts;
using WEN.Audio.Discovery;
using WEN.Audio.Storage;

namespace CatalogInspector;

/// <summary>
/// 本机能力说明书检查器（命令行）。
///
/// 用途：不启动 Host、不连管道，直接跑一遍发现流程，把结果打成人类可读的报表，
/// 并可导出机器可读的 JSON 目录。它既是运维工具，也是验收测试的取证手段。
///
/// 用法：
///   CatalogInspector scan [--deep] [--probe] [--data &lt;dir&gt;] [--json &lt;file&gt;] [--root &lt;dir&gt;] [--kind &lt;kind&gt;]
///   CatalogInspector list [--data &lt;dir&gt;] [--kind &lt;kind&gt;] [--text &lt;text&gt;]
///   CatalogInspector verify [--data &lt;dir&gt;] [--probe] [--id &lt;toolId&gt;]
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // 输出含中文，且常被重定向到文件：统一 UTF-8，避免控制台代码页把书名号/破折号变成乱码。
        Console.OutputEncoding = Encoding.UTF8;

        // --help / -h 出现在任何位置都只打用法：
        // 之前写成只看第一个参数，导致 `scan --help` 真的跑了一轮扫描并写盘。
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help" or "help"))
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        var command = args[0];
        var options = Parse(args.Skip(1).ToArray());
        var dataDir = options.GetValueOrDefault("data")
                      ?? Path.Combine(Path.GetTempPath(), "wen-catalog-inspector");

        await using var database = new PlatformDatabase(StorageOptions.ForDirectory(dataDir));
        await database.InitializeAsync();

        var catalog = new CapabilityCatalog(database);

        return command switch
        {
            "scan" => await ScanAsync(catalog, database, options),
            "list" => await ListAsync(catalog, options),
            "verify" => await VerifyAsync(catalog, options),
            "history" => await HistoryAsync(catalog, options),
            "library" => await LibraryAsync(catalog, options),
            "ecosystem" => await EcosystemAsync(catalog, database, options),
            "diag" => Diag(),
            _ => Unknown(command),
        };
    }

    /// <summary>
    /// 生态视图：自有产品登记、双流关系与本机外部工具汇总。
    ///
    /// 与 scan 的区别：scan 回答"这台机器上装了什么"，ecosystem 回答"我们自己的产品怎么连"。
    /// 两者合在一起才是完整的一张图，所以放在同一个 CLI 里。
    /// </summary>
    private static async Task<int> EcosystemAsync(
        CapabilityCatalog catalog, PlatformDatabase database, Dictionary<string, string?> options)
    {
        var tools = await catalog.ListAsync(new ToolQuery { Limit = 5000 });
        var snapshot = EcosystemRegistry.BuildSnapshot(
            onlineApplicationIds: null,
            externalTools: tools,
            platformDataDirectory: database.Options.DataDirectory);

        Console.WriteLine($"== WEN Audio Ecosystem（schema {snapshot.SchemaVersion}，生成于 {snapshot.GeneratedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}）==");
        Console.WriteLine();
        Console.WriteLine($"[自有产品] {snapshot.Products.Count} 项");
        foreach (var p in snapshot.Products)
        {
            Console.WriteLine($"  {p.ProductId,-20} {p.Version,-14} {p.IntegrationState,-18} {p.RuntimeStatus,-18} {p.Name}");
            Console.WriteLine($"      定位：{p.Positioning}");
            Console.WriteLine($"      能力：{string.Join(", ", p.Capabilities.Select(c => c.CapabilityId))}");
        }

        Console.WriteLine();
        Console.WriteLine($"[本机外部创作能力] 共 {snapshot.ExternalToolCount} 项");
        foreach (var (kind, count) in snapshot.ExternalToolsByKind.OrderByDescending(k => k.Value))
        {
            Console.WriteLine($"  {kind,-18} {count,5}");
        }

        Console.WriteLine();
        Console.WriteLine("[生态协作关系]");
        foreach (var r in snapshot.Relations)
        {
            var mark = r.Kind == EcosystemRelationKind.DataFlow ? "数据流" : "能力流";
            Console.WriteLine($"  [{mark}] {r.From} -> {r.To}");
            Console.WriteLine($"      {r.Description}");
        }

        Console.WriteLine();
        Console.WriteLine("[已知边界]");
        foreach (var caveat in snapshot.Caveats)
        {
            Console.WriteLine($"  - {caveat}");
        }

        if (options.TryGetValue("json", out var jsonPath) && !string.IsNullOrWhiteSpace(jsonPath))
        {
            var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Indented);
            await File.WriteAllTextAsync(jsonPath, json, new UTF8Encoding(false));
            Console.WriteLine();
            Console.WriteLine($"written: {jsonPath}");
        }

        return 0;
    }

    /// <summary>
    /// 诊断：逐个探查扫描器的"地基"是否可用（注册表键、标准目录是否可读）。
    /// 发现结果为 0 时，先看这里——能立刻区分"机器上真没有"和"我们读不到"。
    /// </summary>
    private static int Diag()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        Console.WriteLine("== registry ==");
        foreach (var (hive, view, label) in new[]
                 {
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry64, "HKLM x64"),
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry32, "HKLM x86"),
                     (RegistryHiveKind.CurrentUser, RegistryViewKind.Registry64, "HKCU"),
                 })
        {
            var exists = NativeRegistry.KeyExists(hive, uninstall, view);
            var count = NativeRegistry.EnumSubKeys(hive, uninstall, view).Count;
            Console.WriteLine($"  {label,-10} Uninstall key exists={exists} subkeys={count}");
        }

        var vst = NativeRegistry.ReadValues(RegistryHiveKind.LocalMachine, @"SOFTWARE\VST", RegistryViewKind.Registry32);
        Console.WriteLine($"  HKLM x86   SOFTWARE\\VST values={vst.Count}");

        Console.WriteLine();
        Console.WriteLine("== roots ==");
        foreach (var (label, roots) in new (string, IReadOnlyList<string>)[]
                 {
                     ("vst3", DiscoveryOptions.DefaultVst3Roots()),
                     ("vst2", DiscoveryOptions.DefaultVst2Roots()),
                     ("models", DiscoveryOptions.DefaultModelRoots()),
                     ("presets", DiscoveryOptions.DefaultPresetRoots()),
                     ("libraries", DiscoveryOptions.DefaultLibraryRoots()),
                 })
        {
            foreach (var root in roots)
            {
                var exists = Directory.Exists(root);
                var entries = 0;
                if (exists)
                {
                    try
                    {
                        entries = Directory.EnumerateFileSystemEntries(root).Count();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        entries = -1;
                    }
                }

                Console.WriteLine($"  {label,-10} {(exists ? "ok " : "no ")} entries={entries,5}  {root}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"  PATH entries outside Windows: {CountPathEntries()}");

        return 0;
    }

    private static int CountPathEntries()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 2 && !p.Contains('%'))
            .Where(p => !p.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
            .Count(Directory.Exists);
    }

    private static async Task<int> ScanAsync(
        CapabilityCatalog catalog, PlatformDatabase database, Dictionary<string, string?> options)
    {
        var kinds = options.TryGetValue("kind", out var kindText) && kindText is not null
            ? ParseKinds(kindText)
            : [];

        var request = new DiscoveryRequest
        {
            Kinds = kinds,
            Deep = options.ContainsKey("deep"),
            AllowProcessProbe = options.ContainsKey("probe"),
            ExtraRoots = options.TryGetValue("root", out var root) && root is not null ? [root] : [],
            RootsOnly = options.ContainsKey("root"),
            Incremental = !options.ContainsKey("full"),
        };

        Console.WriteLine($"[scan] data={database.Options.DataDirectory}");
        Console.WriteLine($"[scan] kinds={(kinds.Count == 0 ? "all" : string.Join(",", kinds))} " +
                          $"deep={request.Deep} probe={request.AllowProcessProbe} " +
                          $"rootsOnly={request.RootsOnly} incremental={request.Incremental}");

        var summary = await catalog.DiscoverAsync(request);

        Console.WriteLine();
        Console.WriteLine($"run:      {summary.RunId}");
        Console.WriteLine($"found:    {summary.TotalFound}");
        Console.WriteLine($"added:    {summary.Added}   updated: {summary.Updated}   unchanged: {summary.Unchanged}   " +
                          $"missing: {summary.Missing}   moved: {summary.Moved}   restored: {summary.Restored}");

        if (summary.SkippedScopes.Count > 0)
        {
            Console.WriteLine($"skipped:  {summary.SkippedScopes.Count} unchanged scope(s)");
            foreach (var scope in summary.SkippedScopes.Take(8))
            {
                Console.WriteLine($"  - {scope}");
            }
        }
        Console.WriteLine($"elapsed:  {summary.ElapsedMilliseconds} ms");

        if (summary.ByKind.Count > 0)
        {
            Console.WriteLine("by kind:");
            foreach (var (kind, count) in summary.ByKind.OrderByDescending(k => k.Value))
            {
                Console.WriteLine($"  {kind,-18} {count,5}");
            }
        }

        if (summary.Errors.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"non-fatal issues ({summary.Errors.Count}):");
            foreach (var error in summary.Errors.Take(20))
            {
                Console.WriteLine($"  - {error}");
            }

            if (summary.Errors.Count > 20)
            {
                Console.WriteLine($"  ... {summary.Errors.Count - 20} more");
            }
        }

        var document = await catalog.ExportAsync(new ToolQuery { Limit = 5000 });
        Console.WriteLine();
        Console.WriteLine($"catalog: {document.ToolCount} tools, schema {document.SchemaVersion}, host {document.HostVersion}");
        Console.WriteLine("verification levels:");
        foreach (var level in Enum.GetValues<VerificationLevel>())
        {
            var count = document.Tools.Count(t => t.Level == level);
            if (count > 0)
            {
                Console.WriteLine($"  {level,-14} {count,5}");
            }
        }

        if (options.TryGetValue("json", out var jsonPath) && jsonPath is not null)
        {
            var json = JsonSerializer.Serialize(document, JsonDefaults.Indented);
            await File.WriteAllTextAsync(jsonPath, json, new UTF8Encoding(false));
            Console.WriteLine($"written: {jsonPath}");
        }

        return 0;
    }

    private static async Task<int> ListAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var query = new ToolQuery
        {
            Kinds = options.TryGetValue("kind", out var kindText) && kindText is not null
                ? ParseKinds(kindText)
                : [],
            Text = options.GetValueOrDefault("text"),
            Limit = 500,
        };

        var tools = await catalog.ListAsync(query);
        Console.WriteLine($"{tools.Count} tool(s)");

        foreach (var group in tools.GroupBy(t => t.Kind).OrderBy(g => g.Key))
        {
            Console.WriteLine();
            Console.WriteLine($"== {group.Key} ({group.Count()}) ==");
            foreach (var tool in group.Take(30))
            {
                var vendor = string.IsNullOrWhiteSpace(tool.Vendor) ? "-" : tool.Vendor;
                Console.WriteLine($"  {tool.Level,-14} {tool.State,-9} {Truncate(tool.Name, 44),-44} {Truncate(vendor, 22),-22} {tool.Version}");
            }

            if (group.Count() > 30)
            {
                Console.WriteLine($"  ... {group.Count() - 30} more");
            }
        }

        return 0;
    }

    private static async Task<int> VerifyAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var ids = options.TryGetValue("id", out var id) && id is not null ? new[] { id } : null;
        var results = await catalog.VerifyAsync(ids, options.ContainsKey("probe"));

        Console.WriteLine($"{results.Count} tool(s) verified; {results.Count(r => r.Changed)} changed");
        foreach (var result in results.Where(r => r.Changed).Take(40))
        {
            Console.WriteLine($"  {result.Name}: {result.PreviousLevel} -> {result.Level} ({result.State}) — {result.Note}");
        }

        return 0;
    }

    private static IReadOnlyList<ToolKind> ParseKinds(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => Enum.TryParse<ToolKind>(t, ignoreCase: true, out var kind) ? kind : (ToolKind?)null)
            .Where(k => k is not null)
            .Select(k => k!.Value)
            .ToList();

    private static Dictionary<string, string?> Parse(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = args[++i];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static async Task<int> HistoryAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var limit = options.TryGetValue("limit", out var text) && int.TryParse(text, out var parsed) ? parsed : 8;
        var runId = options.GetValueOrDefault("run");
        var runs = await catalog.GetScanHistoryAsync(limit, runId);

        if (runs.Count == 0)
        {
            Console.WriteLine("no scan history");
            return 0;
        }

        foreach (var run in runs)
        {
            Console.WriteLine($"{run.RunId}  {run.CompletedAt:yyyy-MM-dd HH:mm:ss}  {run.ElapsedMilliseconds} ms" +
                              $"  incremental={run.Incremental}");
            Console.WriteLine($"  found={run.TotalFound} added={run.Added} updated={run.Updated} " +
                              $"moved={run.Moved} missing={run.Missing} unchanged={run.Unchanged}");

            if (run.SkippedScopes.Count > 0)
            {
                Console.WriteLine($"  skipped {run.SkippedScopes.Count} scope(s)");
            }

            foreach (var change in run.Changes.Take(20))
            {
                Console.WriteLine($"   · {change.Kind,-8} {change.ToolName} — {change.Detail}");
            }

            if (run.Changes.Count > 20)
            {
                Console.WriteLine($"   ... {run.Changes.Count - 20} more change(s)");
            }
        }

        return 0;
    }

    private static async Task<int> LibraryAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        if (options.TryGetValue("add", out var addPath) && addPath is not null)
        {
            var label = options.GetValueOrDefault("label");
            var added = await catalog.AddLibraryRootAsync(addPath, label);
            Console.WriteLine($"added: {added.Path} (label={added.Label ?? "-"})");
        }
        else if (options.TryGetValue("remove", out var removePath) && removePath is not null)
        {
            var removed = await catalog.RemoveLibraryRootAsync(removePath);
            Console.WriteLine(removed ? $"removed: {removePath}" : $"not found: {removePath}");
        }

        var roots = await catalog.ListLibraryRootsAsync();
        Console.WriteLine($"library roots: {roots.Count}");
        foreach (var root in roots)
        {
            Console.WriteLine($"  {root.Path}  source={root.Source} available={root.IsAvailable}");
        }

        // 探测候选（只列，不写库）：告诉用户"还有哪些目录看起来像音源库"
        var candidates = CapabilityCatalog.ProbeLibraryCandidates();
        var known = roots.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = candidates.Where(c => !known.Contains(c)).ToList();

        if (unknown.Count > 0)
        {
            Console.WriteLine($"candidate(s) not yet registered ({unknown.Count}):");
            foreach (var candidate in unknown.Take(10))
            {
                Console.WriteLine($"  ? {candidate}");
            }
        }

        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"unknown command '{command}'");
        Console.WriteLine(Usage);
        return 1;
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";

    private const string Usage = """
        WEN Audio Platform — 本机能力说明书检查器

          scan    [--deep] [--probe] [--data <dir>] [--json <file>] [--root <dir>] [--kind <kind>]
          list    [--data <dir>] [--kind <kind>] [--text <text>]
          verify  [--data <dir>] [--probe] [--id <toolId>]
          history [--data <dir>] [--limit <n>] [--run <runId>]
          library [--data <dir>] [--add <dir>] [--label <text>] [--remove <dir>]
          ecosystem [--data <dir>] [--json <file>]
          diag

        --deep    深度扫描（含预设/音源库，慢）
        --probe   允许执行 `<tool> --version` 探测（会启动本机程序，默认关闭）
        --root    只扫指定目录（不读注册表、不扫标准安装位置）
        --kind    application | vst3plugin | vst2plugin | samplelibrary | sampledirectory | preset | localmodel | clitool | sdk
        --full    关闭增量（强制全量重扫）
        """;
}
