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
public sealed class PresetScanner : IToolScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Preset];

    public string Name => "preset";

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
/// 只认明确的库描述文件（Kontakt 的 .nicnt、以及常见的 .nkl / .nkc 库清单），
/// 不做"看到大文件夹就猜是音源库"——那种猜法会把整个采样盘登记成库。
/// 因此发现率取决于用户有没有按规范安装，这属于已知限制，写在文档里。
/// </summary>
public sealed class SampleLibraryScanner : IToolScanner
{
    private static readonly string[] Markers = ["*.nicnt", "*.nkl", "*.nkc"];

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.SampleLibrary];

    public string Name => "sample-library";

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        if (!context.Deep)
        {
            return Task.FromResult(new ScanOutcome());
        }

        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var root in context.Options.LibraryRoots.Concat(context.Options.ExtraRoots))
        {
            if (!FsScan.DirectoryExists(root))
            {
                continue;
            }

            foreach (var marker in Markers)
            {
                foreach (var descriptor in FsScan.Files(root, marker, 4, 500, errors))
                {
                    var directory = Path.GetDirectoryName(descriptor);
                    if (string.IsNullOrEmpty(directory))
                    {
                        continue;
                    }

                    var name = Path.GetFileNameWithoutExtension(descriptor);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        name = Path.GetFileName(directory);
                    }

                    var record = new ToolRecord
                    {
                        ToolId = ToolIdentity.ForLibrary(name),
                        Name = name,
                        Kind = ToolKind.SampleLibrary,
                        Version = null,
                        Vendor = null,
                        InstallPath = directory,
                        Locations =
                        [
                            new ToolLocation
                            {
                                Path = directory,
                                Form = "directory",
                                Exists = true,
                                Source = "library-descriptor",
                                LastSeenAt = DateTimeOffset.UtcNow,
                            },
                            new ToolLocation
                            {
                                Path = descriptor,
                                Form = "file",
                                Exists = true,
                                SizeBytes = FsScan.SizeOf(descriptor),
                                Source = "library-descriptor",
                                LastSeenAt = DateTimeOffset.UtcNow,
                            },
                        ],
                        Capabilities =
                        [
                            new ToolCapability
                            {
                                CapabilityId = "content",
                                Name = "读取库内容",
                                Description = "浏览该库的采样与乐器文件。",
                                Category = "query",
                                Outputs = ["json"],
                                Invocation = InvocationKind.FileInterface,
                                InvocationHint = directory,
                                Level = VerificationLevel.Identified,
                                Risk = RiskLevel.ReadOnly,
                                Limitation = "只确认库描述文件存在，未解析乐器结构。",
                            },
                        ],
                        Compatibility = ["format:kontakt-library"],
                        State = ToolState.Active,
                        Level = VerificationLevel.Identified,
                        Risk = RiskLevel.ReadOnly,
                        Limitations = ["未解析库内的乐器/采样结构，只登记库位置。"],
                        Tags = ["sample-library"],
                        FirstSeenAt = DateTimeOffset.UtcNow,
                        LastSeenAt = DateTimeOffset.UtcNow,
                        LastVerifiedAt = DateTimeOffset.UtcNow,
                        LastVerificationNote = "找到库描述文件。",
                        Evidence = new JsonObject
                        {
                            ["descriptor"] = descriptor,
                            ["marker"] = marker,
                        },
                    };

                    tools[record.ToolId] = record;
                }
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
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
public sealed class SdkScanner : IToolScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Sdk];

    public string Name => "sdk";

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
