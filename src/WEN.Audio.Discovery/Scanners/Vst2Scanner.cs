using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// VST2 插件扫描器。
///
/// 判定方式：DLL 内是否出现 ASCII 标记 `VSTPluginMain`。
/// 这是 VST2 的唯一入口导出名，比"看文件名像不像插件"可靠得多——
/// VST 目录里常年混着头文件、说明、资源 DLL。
///
/// 已知边界（必须如实说明，不能当成完整支持）：
/// - VST2 SDK 已被 Steinberg 停止授权，新宿主普遍不支持；
/// - 32 位插件在 64 位宿主下需要桥接，本平台不做桥接；
/// - 同样不做加载验证。
/// </summary>
public sealed class Vst2Scanner : IToolScanner, IIncrementalScanner
{
    private const string EntryPointMarker = "VSTPluginMain";

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Vst2Plugin];

    public string Name => "vst2";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context) =>
        Roots(context)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => ($"vst2@{root.ToLowerInvariant()}", ScanSignature.ForTree(root, maxDepth: 2)));

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();
        var checkedFiles = 0;

        foreach (var root in Roots(context))
        {
            if (!SafeDirectoryExists(root))
            {
                continue;
            }

            // VST2 目录布局很浅，通常插件直接躺在根目录，也允许一层厂商子目录。
            foreach (var directory in new[] { root }.Concat(SafeSubDirectories(root, errors)))
            {
                foreach (var dll in SafeDlls(directory, context.Options.MaxEntriesPerDirectory, errors))
                {
                    if (context.Cancellation.IsCancellationRequested)
                    {
                        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
                    }

                    checkedFiles++;
                    if (!PeInspector.ContainsAsciiMarker(dll, EntryPointMarker))
                    {
                        continue;
                    }

                    var record = Build(dll, context.Options);
                    if (tools.TryGetValue(record.ToolId, out var existing))
                    {
                        tools[record.ToolId] = existing with
                        {
                            Locations = existing.Locations
                                .Concat(record.Locations)
                                .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                                .Select(g => g.First())
                                .ToList(),
                        };
                    }
                    else
                    {
                        tools[record.ToolId] = record;
                    }
                }
            }
        }

        if (checkedFiles > 0 && tools.Count == 0)
        {
            errors.Add($"scanned {checkedFiles} DLL(s) under VST2 roots, none exported {EntryPointMarker}");
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    private static IEnumerable<string> Roots(ScanContext context)
    {
        foreach (var root in context.Options.Vst2Roots.Concat(context.Options.ExtraRoots))
        {
            yield return root;
        }

        if (!context.Options.ScanRegistry)
        {
            yield break;
        }

        // 安装器把自定义路径写在 HKLM\SOFTWARE\VST，值名 VSTPluginsPath，分号分隔。
        foreach (var view in new[] { RegistryViewKind.Registry64, RegistryViewKind.Registry32 })
        {
            foreach (var key in new[] { @"SOFTWARE\VST", @"SOFTWARE\WOW6432Node\VST" })
            {
                var values = NativeRegistry.ReadValues(RegistryHiveKind.LocalMachine, key, view);
                foreach (var value in values.Values)
                {
                    var paths = value switch
                    {
                        string single => single.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                        string[] many => many,
                        _ => [],
                    };

                    foreach (var path in paths)
                    {
                        if (path.Length > 2 && path.Contains(':'))
                        {
                            yield return path;
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<string> SafeSubDirectories(string directory, List<string> errors)
    {
        try
        {
            return Directory.EnumerateDirectories(directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errors.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private static IEnumerable<string> SafeDlls(string directory, int limit, List<string> errors)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.dll")
                .Take(limit)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errors.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private static ToolRecord Build(string dll, DiscoveryOptions options)
    {
        var facts = PeInspector.Inspect(dll);
        var fallbackName = Path.GetFileNameWithoutExtension(dll);
        var name = FirstNonEmpty(facts.ProductName, facts.FileDescription, fallbackName)!;
        var vendor = FirstNonEmpty(facts.CompanyName);
        var version = FirstNonEmpty(facts.FileVersion, facts.ProductVersion);

        var toolId = ToolIdentity.ForVst2(vendor, name, dll);

        var capabilities = new List<ToolCapability>
        {
            new()
            {
                CapabilityId = "presence",
                Name = "存在性",
                Description = "DLL 内存在 VST2 入口导出名，判定为 VST2 插件。",
                Category = "query",
                Outputs = ["path"],
                Invocation = InvocationKind.FileInterface,
                Level = VerificationLevel.Identified,
                Risk = RiskLevel.ReadOnly,
                Supports = ["确认 DLL 是 VST2 插件", "读取安装路径与版本"],
                DoesNotSupport = ["确认插件能否被加载"],
                Stability = AutomationStability.Stable,
            },
            new()
            {
                CapabilityId = "host-load",
                Name = "宿主加载",
                Description = "由支持 VST2 的宿主加载。",
                Category = "operation",
                Outputs = ["plugin-instance"],
                Invocation = InvocationKind.PluginHost,
                Level = VerificationLevel.Discovered,
                Risk = RiskLevel.Normal,
                Limitation = "未做加载验证；VST2 已停止授权，可加载的宿主有限。",
                Supports = ["在支持 VST2 的宿主中加载"],
                DoesNotSupport = ["在 Platform 进程内加载", "在 64 位宿主中直接加载 32 位插件（需桥接）"],
                ExternalDependencies = ["vst2-host"],
                Stability = AutomationStability.Unknown,
            },
        };

        var limitations = new List<string>
        {
            "VST2 SDK 已停止授权，宿主支持在缩小。",
            "未做加载/参数/音频处理验证，当前只到识别级。",
        };

        if (facts is { IsValidPe: true } && !facts.MatchesHost)
        {
            limitations.Add($"插件架构为 {facts.Machine}，与 64 位宿主不兼容，需要桥接（本平台不提供）。");
        }

        var compatibility = new List<string> { "format:vst2" };
        if (facts is { IsValidPe: true })
        {
            compatibility.Add($"binary:{facts.Machine}");
        }

        return new ToolRecord
        {
            ToolId = toolId,
            Name = name,
            Kind = ToolKind.Vst2Plugin,
            Version = version,
            Vendor = vendor,
            InstallPath = Path.GetDirectoryName(dll),
            ExecutablePath = dll,
            Locations =
            [
                new ToolLocation
                {
                    Path = dll,
                    Form = "dll",
                    Exists = true,
                    SizeBytes = facts.SizeBytes,
                    Source = "vst2:dll-scan",
                    LastSeenAt = DateTimeOffset.UtcNow,
                },
            ],
            Capabilities = capabilities,
            Dependencies = ["vst2-host"],
            Compatibility = compatibility,
            State = ToolState.Active,
            Level = VerificationLevel.Identified,
            Risk = RiskLevel.Normal,
            Limitations = limitations,
            Tags = ["vst2"],
            FirstSeenAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            LastVerificationNote = "在 DLL 中找到 VSTPluginMain 入口标记。",
            Evidence = new JsonObject
            {
                ["detection"] = "export-name-ascii-scan",
                ["marker"] = EntryPointMarker,
                ["binaryArchitecture"] = facts.Machine,
            },
            ContentSignature = options.ComputeSignatures ? PeInspector.ContentSignature(dll) : null,
        };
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
