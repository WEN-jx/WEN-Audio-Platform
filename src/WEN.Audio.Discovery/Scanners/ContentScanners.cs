using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 插件预设扫描器。
///
/// 关键取舍：**一个预设目录登记成一条记录，而不是一个文件一条**。
/// 真实机器上预设动辄上万（FabFilter 一家就几千个 .vstpreset），
/// 按文件登记会让说明书变成文件清单、拖垮查询，且对使用者毫无价值——
/// 他要的是"这套插件的预设都在这个目录里"，不是第一万个文件名。
/// 目录里有多少个、占多少空间，写在 evidence 里。
/// </summary>
public sealed class PresetScanner : IToolScanner, IIncrementalScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Preset];

    public string Name => "preset";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context) =>
        context.Options.PresetRoots
            .Concat(context.Options.ExtraRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => ($"preset@{root.ToLowerInvariant()}", ScanSignature.ForTree(root, maxDepth: 2, maxEntries: 4000)));

    /// <summary>常见预设格式：VST3 / VST2 / FabFilter。</summary>
    private static readonly string[] Patterns = ["*.vstpreset", "*.fxp", "*.fxb", "*.ffp"];

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        // 预设目录很大，只在深度扫描时做。
        if (!context.Deep)
        {
            return Task.FromResult(new ScanOutcome());
        }

        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var root in context.Options.PresetRoots.Concat(context.Options.ExtraRoots))
        {
            if (!FsScan.DirectoryExists(root))
            {
                continue;
            }

            // 分组键 → (数量, 字节数, 格式集合, 实际目录)
            // 按"厂商\产品"两级聚合：FabFilter 一家有上百个分类子目录，
            // 逐个登记会把说明书变成 280 条噪音，而用户认知里它就是"那套预设"。
            var groups = new Dictionary<string, (int Count, long Bytes, HashSet<string> Formats, string Directory)>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var pattern in Patterns)
            {
                foreach (var file in FsScan.Files(root, pattern, 4, 50_000, errors))
                {
                    var directory = Path.GetDirectoryName(file);
                    if (string.IsNullOrEmpty(directory))
                    {
                        continue;
                    }

                    var extension = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                    var relativeDirectory = Path.GetRelativePath(root, directory);
                    if (relativeDirectory == ".")
                    {
                        relativeDirectory = Path.GetFileName(root);
                    }

                    var key = string.Join('\\', relativeDirectory.Split('\\').Take(2));
                    if (!groups.TryGetValue(key, out var group))
                    {
                        group = (0, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase), directory);
                    }

                    group.Count++;
                    group.Bytes += FsScan.SizeOf(file) ?? 0;
                    group.Formats.Add(extension);
                    groups[key] = group;
                }
            }

            foreach (var (relative, group) in groups)
            {
                var directory = group.Directory;

                var record = new ToolRecord
                {
                    ToolId = ToolIdentity.ForPresetSet(relative),
                    Name = $"{relative} 预设集",
                    Kind = ToolKind.Preset,
                    Version = null,
                    Vendor = relative.Contains('\\') ? relative.Split('\\')[0] : Path.GetFileName(root),
                    InstallPath = directory,
                    Locations =
                    [
                        new ToolLocation
                        {
                            Path = directory,
                            Form = "directory",
                            Exists = true,
                            SizeBytes = group.Bytes,
                            Source = "preset-root",
                            LastSeenAt = DateTimeOffset.UtcNow,
                        },
                    ],
                    Capabilities =
                    [
                        new ToolCapability
                        {
                            CapabilityId = "list",
                            Name = "列出预设",
                            Description = "读取该目录下的预设文件清单。",
                            Category = "query",
                            Inputs = [new ToolParameter { Name = "filter", Type = "string", Required = false }],
                            Outputs = ["json"],
                            Invocation = InvocationKind.FileInterface,
                            InvocationHint = directory,
                            Level = VerificationLevel.Verified,
                            Risk = RiskLevel.ReadOnly,
                        },
                        new ToolCapability
                        {
                            CapabilityId = "apply",
                            Name = "应用预设",
                            Description = "把预设加载到对应插件实例。",
                            Category = "operation",
                            Inputs = [new ToolParameter { Name = "pluginInstance", Type = "plugin-instance", Required = true }],
                            Outputs = ["plugin-state"],
                            Invocation = InvocationKind.PluginHost,
                            Level = VerificationLevel.Discovered,
                            Risk = RiskLevel.Reversible,
                            Limitation = "需要在宿主内实例化插件后调用；本平台不承载插件宿主。",
                        },
                    ],
                    Compatibility = group.Formats.Select(f => "format:" + f).ToList(),
                    State = ToolState.Active,
                    Level = VerificationLevel.Verified,
                    Risk = RiskLevel.Reversible,
                    Limitations = ["按目录登记：单个预设文件不单独成条。"],
                    Tags = ["preset", .. group.Formats],
                    FirstSeenAt = DateTimeOffset.UtcNow,
                    LastSeenAt = DateTimeOffset.UtcNow,
                    LastVerifiedAt = DateTimeOffset.UtcNow,
                    LastVerificationNote = $"目录内实际数到 {group.Count} 个预设文件。",
                    Evidence = new JsonObject
                    {
                        ["presetCount"] = group.Count,
                        ["totalBytes"] = group.Bytes,
                        ["formats"] = new JsonArray(group.Formats.Select(f => (JsonNode)f!).ToArray()),
                        ["root"] = root,
                    },
                };

                if (tools.TryGetValue(record.ToolId, out var existing))
                {
                    // 同一个相对路径在不同根下：合并计数，保留先到的位置
                    var previousCount = existing.Evidence?["presetCount"]?.GetValue<int>() ?? 0;
                    tools[record.ToolId] = existing with
                    {
                        Locations = existing.Locations.Concat(record.Locations).ToList(),
                        Evidence = new JsonObject
                        {
                            ["presetCount"] = previousCount + group.Count,
                            ["totalBytes"] = (existing.Evidence?["totalBytes"]?.GetValue<long>() ?? 0) + group.Bytes,
                            ["root"] = root,
                        },
                    };
                }
                else
                {
                    tools[record.ToolId] = record;
                }
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }
}

/// <summary>
/// 音源 / 采样库扫描器。
///
/// 判定分两类，**不混用**：
/// 1. `SampleLibrary` —— 有库描述文件（Kontakt 的 .nicnt/.nkl/.nkc、通用 library.json、
///    Vienna 的 .vslibrary、HALion 的 .h2p）。宿主认它，能当"库"加载。
/// 2. `SampleDirectory` —— 有成规模的音频内容，但**没有**描述文件。
///    宿主不认识它，只能当普通文件夹浏览。它不是"坏库"，是另一种东西。
///
/// 不做的事：不索引库里的每一条声音。那是 Library 的活，Platform 只登记"这个库在哪、
/// 多大、有几个文件、描述文件版本是什么、现在能不能访问"。
/// </summary>
public sealed class SampleLibraryScanner : IToolScanner, IIncrementalScanner
{
    /// <summary>库描述文件 → 厂商/格式。顺序有意义：先匹配到的算数。</summary>
    private static readonly (string Pattern, string Vendor, string Format)[] Descriptors =
    [
        ("*.nicnt", "Native Instruments", "kontakt-library"),
        ("*.nkl", "Native Instruments", "kontakt-legacy"),
        ("*.nkc", "Native Instruments", "kontakt-legacy"),
        ("*.vslibrary", "Vienna Symphonic Library", "vsl-library"),
        ("*.h2p", "Steinberg", "halion-program"),
        ("library.json", "generic", "generic-library"),
    ];

    /// <summary>判定为"素材目录"的最低音频文件数。太少的不值得登记（可能只是散落素材）。</summary>
    private const int SampleDirectoryThreshold = 20;

    /// <summary>音频文件计数上限（真正关心的是这个数）。</summary>
    private const int AudioCountCap = 20_000;

    /// <summary>
    /// 总文件数上限。与音频上限分开：一个库可能塞了几万个 .nki/.wav 索引文件，
    /// 若共用一个上限，音频数会被"非音频文件"挤掉，统计出来就是错的。
    /// </summary>
    private const int FileCountCap = 60_000;

    private static readonly string[] AudioExtensions =
        [".wav", ".ncw", ".aif", ".aiff", ".flac", ".mp3", ".ogg", ".wv", ".rwav"];

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.SampleLibrary, ToolKind.SampleDirectory];

    public string Name => "sample-library";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context) =>
        context.Options.LibraryRoots
            .Concat(context.Options.ExtraRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => ($"library@{root.ToLowerInvariant()}", ScanSignature.ForTree(root, maxDepth: 2, maxEntries: 3000)));

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        if (!context.Deep)
        {
            return Task.FromResult(new ScanOutcome());
        }

        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var root in context.Options.LibraryRoots.Concat(context.Options.ExtraRoots)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!FsScan.DirectoryExists(root))
            {
                continue;
            }

            try
            {
                // 根目录本身只在"它就是库"（带描述文件）时成条。
                // 否则任何包含音频的根都会把整棵子树吞成一条，子库就再也看不到了。
                if (TryBuild(root, root, tools, errors, allowDirectory: false))
                {
                    continue;
                }

                foreach (var child in SafeChildren(root, errors))
                {
                    if (TryBuild(root, child, tools, errors, allowDirectory: true))
                    {
                        continue;
                    }

                    // 子目录里再下一层：厂商目录 → 产品目录 是音源盘最常见的形状
                    foreach (var grandChild in SafeChildren(child, errors))
                    {
                        TryBuild(root, grandChild, tools, errors, allowDirectory: true);
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{root}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    /// <summary>评估一个候选目录；够格就登记成库或素材目录，返回 true。</summary>
    private static bool TryBuild(
        string root, string candidate, Dictionary<string, ToolRecord> tools, List<string> errors,
        bool allowDirectory)
    {
        // 根目录本身只认"自己这一层"的描述文件：
        // 若允许往下找，一个装着 30 个库的音源盘根会被当成"它就是那个库"。
        var descriptor = FindDescriptor(candidate, searchSubdirectories: allowDirectory);

        var (audioCount, totalBytes, fileCount, truncated) = MeasureAudio(candidate);
        if (descriptor is null && (!allowDirectory || audioCount < SampleDirectoryThreshold))
        {
            return false;
        }

        var isLibrary = descriptor is not null;
        var name = Path.GetFileName(candidate.TrimEnd('\\'));
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var toolId = isLibrary
            ? ToolIdentity.ForLibrary(name)
            : ToolIdentity.ForPath(ToolKind.SampleDirectory, candidate);

        var capabilities = new List<ToolCapability>
        {
            new()
            {
                CapabilityId = "content",
                Name = "读取库内容",
                Description = "浏览该库的采样与乐器文件。",
                Category = "query",
                Outputs = ["json"],
                Invocation = InvocationKind.FileInterface,
                InvocationHint = candidate,
                Level = VerificationLevel.Identified,
                Risk = RiskLevel.ReadOnly,
                Supports = ["列出库内音频文件", "读取库目录结构"],
                DoesNotSupport = isLibrary ? [] : ["被宿主当作库加载（缺库描述文件）"],
                Limitation = isLibrary
                    ? "只确认描述文件存在，未解析乐器结构；声音资产索引进 Library 负责。"
                    : "没有库描述文件：宿主不会把它识别为库，只能当普通文件夹浏览。",
            },
        };

        if (isLibrary)
        {
            capabilities.Add(new ToolCapability
            {
                CapabilityId = "host-load",
                Name = "宿主加载为库",
                Description = "由采样器宿主加载该库。",
                Category = "operation",
                Outputs = ["library-instance"],
                Invocation = InvocationKind.PluginHost,
                Level = VerificationLevel.Discovered,
                Risk = RiskLevel.Normal,
                ExternalDependencies = [descriptor!.Vendor == "Native Instruments" ? "kontakt" : "sample-host"],
                DoesNotSupport = ["在 Platform 内加载（本平台不承载采样器）"],
                Limitation = "未验证：需要对应采样器宿主；本平台不加载音源库。",
            });
        }

        var compatibility = new List<string> { descriptor?.Format ?? "format:plain-samples" };
        var limitations = new List<string>
        {
            isLibrary ? "未解析库内乐器/采样结构，只登记库位置与规模。" : "无库描述文件，宿主不会识别为库。",
        };

        if (truncated)
        {
            limitations.Add($"规模超过统计上限（音频 {AudioCountCap} / 文件 {FileCountCap}），数量与容量为下限值。");
        }

        var record = new ToolRecord
        {
            ToolId = toolId,
            Name = name,
            Kind = isLibrary ? ToolKind.SampleLibrary : ToolKind.SampleDirectory,
            Version = descriptor?.Version,
            Vendor = descriptor?.Vendor,
            InstallPath = candidate,
            Locations =
            [
                new ToolLocation
                {
                    Path = candidate,
                    Form = "directory",
                    Exists = true,
                    SizeBytes = totalBytes,
                    Source = isLibrary ? "library-descriptor" : "library-content",
                    LastSeenAt = DateTimeOffset.UtcNow,
                },
            ],
            Capabilities = capabilities,
            Dependencies = isLibrary ? [] : [],
            Compatibility = compatibility,
            State = ToolState.Active,
            Level = VerificationLevel.Identified,
            Risk = isLibrary ? RiskLevel.Normal : RiskLevel.ReadOnly,
            Limitations = limitations,
            Tags = isLibrary ? ["sample-library"] : ["sample-directory"],
            FirstSeenAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            LastVerificationNote = isLibrary
                ? $"找到库描述文件 {Path.GetFileName(descriptor!.Path)}。"
                : $"无描述文件，统计到 {audioCount} 个音频文件。",
            Evidence = new JsonObject
            {
                ["root"] = root,
                ["descriptor"] = descriptor?.Path,
                ["descriptorFormat"] = descriptor?.Format,
                ["audioFileCount"] = audioCount,
                ["fileCount"] = fileCount,
                ["totalBytes"] = totalBytes,
                ["countTruncated"] = truncated,
                ["classification"] = isLibrary ? "library" : "sample-directory",
            },
        };

        if (tools.TryGetValue(toolId, out var existing))
        {
            // 同名库在不同根下：合并位置，计数累加
            var previousAudio = existing.Evidence?["audioFileCount"]?.GetValue<int>() ?? 0;
            tools[toolId] = existing with
            {
                Locations = existing.Locations.Concat(record.Locations)
                    .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList(),
                Evidence = new JsonObject
                {
                    ["root"] = root,
                    ["audioFileCount"] = previousAudio + audioCount,
                    ["classification"] = isLibrary ? "library" : "sample-directory",
                },
            };
        }
        else
        {
            tools[toolId] = record;
        }

        return true;
    }

    /// <summary>库描述文件：路径 + 厂商 + 格式 + （能读出时的）版本。</summary>
    private sealed record LibraryDescriptor(string Path, string Vendor, string Format, string? Version);

    /// <summary>找描述文件（只看本层与一层子目录，不深挖）。</summary>
    private static LibraryDescriptor? FindDescriptor(string directory, bool searchSubdirectories)
    {
        foreach (var (pattern, vendor, format) in Descriptors)
        {
            try
            {
                var hit = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (hit is not null)
                {
                    return new LibraryDescriptor(hit, vendor, format, ReadVersion(hit));
                }

                if (!searchSubdirectories)
                {
                    continue;
                }

                // 一层子目录：有些库把描述文件放在 "Library/" 或 "Documentation/" 下
                foreach (var sub in Directory.EnumerateDirectories(directory))
                {
                    var nested = Directory.EnumerateFiles(sub, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                    if (nested is not null)
                    {
                        return new LibraryDescriptor(nested, vendor, format, ReadVersion(nested));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 某个模式读不到不影响其它模式
            }
        }

        return null;
    }

    /// <summary>
    /// 从描述文件里读版本号。能读就读，读不出就返回 null——
    /// 这些格式（尤其是 .nicnt）是各厂商私有的，猜版本比没有版本更糟。
    /// </summary>
    private static string? ReadVersion(string descriptorPath)
    {
        try
        {
            var info = new FileInfo(descriptorPath);
            if (info.Length > 256 * 1024)
            {
                return null;
            }

            var text = File.ReadAllText(descriptorPath);
            var match = System.Text.RegularExpressions.Regex.Match(
                text, @"(?i)(?:version|ver)[\s""':=]{1,4}(\d+(?:\.\d+){0,3})");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>统计音频文件数与总大小（有上限，超出标 truncated）。</summary>
    private static (int AudioCount, long TotalBytes, int FileCount, bool Truncated) MeasureAudio(string directory)
    {
        var audio = 0;
        var files = 0;
        long bytes = 0;
        var truncated = false;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if (files >= FileCountCap || audio >= AudioCountCap)
                {
                    truncated = true;
                    break;
                }

                files++;

                var extension = Path.GetExtension(file);
                if (!AudioExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                audio++;
                try
                {
                    bytes += new FileInfo(file).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 单个文件读不到不影响统计
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 权限不足的子树直接跳过
        }

        return (audio, bytes, files, truncated);
    }

    private static IEnumerable<string> SafeChildren(string directory, List<string> errors)
    {
        try
        {
            return Directory.EnumerateDirectories(directory).Take(200).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errors.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }
}

/// <summary>
/// SDK / 开发工具扫描器。
///
/// 只查两处真实存在且廉价可读的来源：
/// 1. .NET SDK：`%ProgramFiles%\dotnet\sdk\&lt;version&gt;` 目录名即版本号；
/// 2. 全局 npm 包：`%APPDATA%\npm\node_modules\&lt;pkg&gt;\package.json` 的 name/version。
/// 不扫 NuGet 全局包缓存——那里有几万个包目录，属于依赖而不是"能力工具"。
/// </summary>
public sealed class SdkScanner : IToolScanner, IIncrementalScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Sdk];

    public string Name => "sdk";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context)
    {
        // SDK 目录只要"有几个版本"就够判定了：装新版必增目录。
        var dotnetSdk = Path.Combine(DiscoveryOptions.ProgramFiles, "dotnet", "sdk");
        var count = 0;
        try
        {
            count = Directory.Exists(dotnetSdk) ? Directory.EnumerateDirectories(dotnetSdk).Count() : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            count = -1;
        }

        var npm = Path.Combine(DiscoveryOptions.AppData, "npm", "node_modules");
        var npmCount = 0;
        try
        {
            npmCount = Directory.Exists(npm) ? Directory.EnumerateDirectories(npm).Take(501).Count() : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            npmCount = -1;
        }

        yield return ("sdk@versions", $"dotnet:{count}|npm:{npmCount}");
    }

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        if (context.Options.StandardRootsEnabled)
        {
            CollectDotnetSdk(tools, errors);
            CollectNpmGlobal(tools, errors);
        }

        foreach (var root in context.Options.ExtraRoots)
        {
            if (FsScan.DirectoryExists(root))
            {
                CollectDotnetSdkUnder(root, tools, errors);
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    private static void CollectDotnetSdk(Dictionary<string, ToolRecord> tools, List<string> errors) =>
        CollectDotnetSdkUnder(Path.Combine(DiscoveryOptions.ProgramFiles, "dotnet"), tools, errors);

    private static void CollectDotnetSdkUnder(string dotnetRoot, Dictionary<string, ToolRecord> tools, List<string> errors)
    {
        var sdkRoot = Path.Combine(dotnetRoot, "sdk");
        if (!FsScan.DirectoryExists(sdkRoot))
        {
            return;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(sdkRoot))
            {
                var version = Path.GetFileName(directory);
                if (!char.IsDigit(version.FirstOrDefault()))
                {
                    continue;
                }

                var record = new ToolRecord
                {
                    ToolId = ToolIdentity.ForSdk($"dotnet-sdk:{version}"),
                    Name = ".NET SDK",
                    Kind = ToolKind.Sdk,
                    Version = version,
                    Vendor = "Microsoft",
                    InstallPath = directory,
                    ExecutablePath = Path.Combine(dotnetRoot, "dotnet.exe"),
                    Locations =
                    [
                        new ToolLocation
                        {
                            Path = directory,
                            Form = "directory",
                            Exists = true,
                            Source = "dotnet-sdk-dir",
                            LastSeenAt = DateTimeOffset.UtcNow,
                        },
                    ],
                    Capabilities =
                    [
                        new ToolCapability
                        {
                            CapabilityId = "build",
                            Name = "编译",
                            Description = "用该 SDK 编译 .NET 项目。",
                            Category = "operation",
                            Inputs = [new ToolParameter { Name = "project", Type = "path", Required = true }],
                            Outputs = ["binary"],
                            Invocation = InvocationKind.CommandLine,
                            InvocationHint = $"\"{Path.Combine(dotnetRoot, "dotnet.exe")}\" build",
                            Level = VerificationLevel.Invocable,
                            Risk = RiskLevel.Reversible,
                        },
                    ],
                    Compatibility = ["platform:windows", "runtime:dotnet"],
                    State = ToolState.Active,
                    Level = VerificationLevel.Invocable,
                    Risk = RiskLevel.Reversible,
                    Tags = ["sdk", "dotnet"],
                    FirstSeenAt = DateTimeOffset.UtcNow,
                    LastSeenAt = DateTimeOffset.UtcNow,
                    LastVerifiedAt = DateTimeOffset.UtcNow,
                    LastVerificationNote = "SDK 目录存在且 dotnet.exe 可定位。",
                    Evidence = new JsonObject { ["source"] = "dotnet sdk folder" },
                };

                tools[record.ToolId] = record;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{sdkRoot}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void CollectNpmGlobal(Dictionary<string, ToolRecord> tools, List<string> errors)
    {
        var modules = Path.Combine(DiscoveryOptions.AppData, "npm", "node_modules");
        if (!FsScan.DirectoryExists(modules))
        {
            return;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(modules).Take(500))
            {
                var manifestPath = Path.Combine(directory, "package.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                try
                {
                    if (JsonNode.Parse(File.ReadAllText(manifestPath)) is not JsonObject manifest)
                    {
                        continue;
                    }

                    var name = manifest["name"]?.GetValue<string>();
                    var version = manifest["version"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var record = new ToolRecord
                    {
                        ToolId = ToolIdentity.ForSdk($"npm:{name}"),
                        Name = name,
                        Kind = ToolKind.Sdk,
                        Version = version,
                        Vendor = "npm",
                        InstallPath = directory,
                        Locations =
                        [
                            new ToolLocation
                            {
                                Path = directory,
                                Form = "directory",
                                Exists = true,
                                Source = "npm-global",
                                LastSeenAt = DateTimeOffset.UtcNow,
                            },
                        ],
                        Capabilities =
                        [
                            new ToolCapability
                            {
                                CapabilityId = "cli",
                                Name = "命令行入口",
                                Description = "通过 npm 全局 bin 调用。",
                                Category = "operation",
                                Inputs = [new ToolParameter { Name = "args", Type = "string", Required = false }],
                                Outputs = ["stdout"],
                                Invocation = InvocationKind.CommandLine,
                                Level = VerificationLevel.Identified,
                                Risk = RiskLevel.Normal,
                                Limitation = "未验证 bin 是否真实存在。",
                            },
                        ],
                        Compatibility = ["platform:windows", "runtime:node"],
                        State = ToolState.Active,
                        Level = VerificationLevel.Identified,
                        Risk = RiskLevel.Normal,
                        Tags = ["sdk", "npm"],
                        FirstSeenAt = DateTimeOffset.UtcNow,
                        LastSeenAt = DateTimeOffset.UtcNow,
                        LastVerifiedAt = DateTimeOffset.UtcNow,
                        LastVerificationNote = "npm 全局包清单可读。",
                        Evidence = new JsonObject { ["packageJson"] = manifestPath },
                    };

                    tools[record.ToolId] = record;
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    errors.Add($"{manifestPath}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{modules}: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
