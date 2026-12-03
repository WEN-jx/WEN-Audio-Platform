using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// VST3 插件扫描器。
///
/// 识别方式（按可靠性排序）：
/// 1. `Contents/moduleinfo.json` —— VST3 SDK 生成的模块清单，含 Name / Vendor / Version / Class CID。
///    CID 是插件自己声明的类标识，与安装路径无关，用它做 ToolId 最稳。
/// 2. `Contents/x86_64-win/*.vst3` 二进制的版本资源 —— 老插件没有 moduleinfo 时的退路。
/// 3. 文件名 —— 最后兜底。
///
/// **重要**：本扫描器不加载插件。VST3 的"能加载/能读参数/能处理音频"必须由真实宿主进程完成，
/// 这里一律标为未验证，并在 Limitations 里写清楚缺什么。
/// </summary>
public sealed class Vst3Scanner : IToolScanner, IIncrementalScanner
{
    private const string ModuleInfoRelative = @"Contents\moduleinfo.json";

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Vst3Plugin];

    public string Name => "vst3";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context) =>
        Roots(context)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => ($"vst3@{root.ToLowerInvariant()}", ScanSignature.ForTree(root, maxDepth: 3)));

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var root in Roots(context))
        {
            if (!SafeDirectoryExists(root))
            {
                continue;
            }

            try
            {
                foreach (var candidate in EnumerateCandidates(root, context.Options.MaxEntriesPerDirectory, errors))
                {
                    if (context.Cancellation.IsCancellationRequested)
                    {
                        break;
                    }

                    var record = Build(candidate, context.Options, context.AllowProcessProbe, errors);
                    if (record is null)
                    {
                        continue;
                    }

                    if (tools.TryGetValue(record.ToolId, out var existing))
                    {
                        // 同款插件的第二份拷贝：合并位置，保留最先发现的主路径。
                        tools[record.ToolId] = existing with
                        {
                            Locations = existing.Locations
                                .Concat(record.Locations)
                                .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                                .Select(g => g.First())
                                .ToList(),
                            Level = existing.Level >= record.Level ? existing.Level : record.Level,
                        };
                    }
                    else
                    {
                        tools[record.ToolId] = record;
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

    /// <summary>标准目录 + 注册表登记的额外目录。</summary>
    private static IEnumerable<string> Roots(ScanContext context)
    {
        foreach (var root in context.Options.Vst3Roots.Concat(context.Options.ExtraRoots))
        {
            yield return root;
        }

        if (!context.Options.ScanRegistry)
        {
            yield break;
        }

        // VST3 SDK 安装器会把自定义路径写在这里（值为 REG_SZ，分号分隔）。
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry64),
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry32),
                 })
        {
            var values = NativeRegistry.ReadValues(hive, @"SOFTWARE\VST3", view);
            foreach (var value in values.Values)
            {
                if (value is not string paths)
                {
                    continue;
                }

                foreach (var path in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (path.Length > 2 && path.Contains(':'))
                    {
                        yield return path;
                    }
                }
            }

            // 多字符串值的另一条常见写法
            if (values.GetValueOrDefault("VST3 Plug-Ins Path") is string[] multi)
            {
                foreach (var path in multi)
                {
                    yield return path;
                }
            }
        }
    }

    /// <summary>
    /// 枚举 .vst3 目录（bundle）与 .vst3 文件（裸二进制）。
    /// 只下探两层：`Root\Vendor\Foo.vst3` 是常见布局，再深就是在遍历整个 Program Files。
    /// </summary>
    private static IEnumerable<string> EnumerateCandidates(string root, int limit, List<string> errors)
    {
        var found = 0;
        foreach (var entry in SafeEnumerate(root, errors))
        {
            if (found >= limit)
            {
                errors.Add($"{root}: entry cap {limit} reached, remaining entries skipped");
                yield break;
            }

            if (entry.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
            {
                found++;
                yield return entry;
                continue;
            }

            if (!Directory.Exists(entry))
            {
                continue;
            }

            // 再下探一层（厂商子目录）
            foreach (var nested in SafeEnumerate(entry, errors))
            {
                if (nested.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                {
                    found++;
                    yield return nested;
                    if (found >= limit)
                    {
                        yield break;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> SafeEnumerate(string directory, List<string> errors)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errors.Add($"{directory}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private static ToolRecord? Build(string candidate, DiscoveryOptions options, bool allowProbe, List<string> errors)
    {
        try
        {
            var isBundle = Directory.Exists(candidate);
            var binary = isBundle ? FindBinary(candidate) : candidate;
            JsonObject? moduleInfo = null;

            if (isBundle)
            {
                var infoPath = Path.Combine(candidate, ModuleInfoRelative);
                if (File.Exists(infoPath))
                {
                    try
                    {
                        moduleInfo = JsonNode.Parse(File.ReadAllText(infoPath)) as JsonObject;
                    }
                    catch (Exception ex) when (ex is JsonException or IOException)
                    {
                        errors.Add($"{infoPath}: moduleinfo unreadable ({ex.Message})");
                    }
                }
            }

            var facts = binary is not null ? PeInspector.Inspect(binary) : null;

            // VST3 规范要求导出 GetPluginFactory。这是"这个 DLL 真是 VST3 插件"的
            // 独立证据：文件名叫 .vst3 不算，导出表里有入口才算。
            var exportsFactory = binary is not null &&
                                 PeInspector.ContainsAsciiMarker(binary, "GetPluginFactory");

            var declaredName = moduleInfo?["Name"]?.GetValue<string>();
            var declaredVendor = moduleInfo?["Vendor"]?.GetValue<string>();
            var declaredVersion = moduleInfo?["Version"]?.GetValue<string>();
            var cid = ReadFirstCid(moduleInfo);

            var fallbackName = Path.GetFileNameWithoutExtension(candidate.TrimEnd('\\'));
            var name = FirstNonEmpty(declaredName, facts?.ProductName, fallbackName)!;
            var vendor = FirstNonEmpty(declaredVendor, facts?.CompanyName);
            var version = FirstNonEmpty(declaredVersion, facts?.FileVersion, facts?.ProductVersion);

            var toolId = ToolIdentity.ForVst3(cid, vendor, name, candidate);

            var (level, note) = DetermineLevel(moduleInfo, facts, declaredVendor, declaredName, exportsFactory, isBundle);

            var capabilities = new List<ToolCapability>
            {
                new()
                {
                    CapabilityId = "presence",
                    Name = "存在性",
                    Description = "插件文件已在本机找到。",
                    Category = "query",
                    Outputs = ["path"],
                    Invocation = InvocationKind.FileInterface,
                    Level = VerificationLevel.Verified,
                    Risk = RiskLevel.ReadOnly,
                    Supports = ["确认插件已安装", "读取安装路径与版本"],
                    DoesNotSupport = ["确认插件能否被加载"],
                    Stability = AutomationStability.Stable,
                },
                new()
                {
                    CapabilityId = "host-load",
                    Name = "宿主加载",
                    Description = "由 VST3 宿主进程实例化该插件。",
                    Category = "operation",
                    Outputs = ["plugin-instance"],
                    Invocation = InvocationKind.PluginHost,
                    Level = VerificationLevel.Discovered,
                    Risk = RiskLevel.Normal,
                    Limitation = "未做加载验证：需要原生 VST3 宿主进程，本版本 Platform 不承载音频引擎。",
                    Supports = ["在支持 VST3 的宿主中实例化"],
                    DoesNotSupport = ["在 Platform 进程内加载（会把 Host 暴露在插件崩溃风险下）"],
                    ExternalDependencies = ["vst3-host"],
                    RequiresUserConfirmation = false,
                    Stability = AutomationStability.Unknown,
                },
                new()
                {
                    CapabilityId = "parameters",
                    Name = "读取参数",
                    Description = "枚举插件参数与当前取值。",
                    Category = "query",
                    Outputs = ["json"],
                    Invocation = InvocationKind.PluginHost,
                    Level = VerificationLevel.Discovered,
                    Risk = RiskLevel.ReadOnly,
                    Limitation = "需在宿主内实例化后才有参数表；未验证。",
                    Supports = ["枚举插件参数", "读取当前参数值"],
                    DoesNotSupport = ["写入参数（未验证）"],
                    ExternalDependencies = ["vst3-host"],
                    Stability = AutomationStability.Unknown,
                },
                new()
                {
                    CapabilityId = "process-audio",
                    Name = "音频处理",
                    Description = "接收音频并输出处理结果。",
                    Category = "operation",
                    Inputs = [new ToolParameter { Name = "buffer", Type = "audio/buffer", Required = true }],
                    Outputs = ["audio/buffer"],
                    Invocation = InvocationKind.PluginHost,
                    Level = VerificationLevel.Discovered,
                    Risk = RiskLevel.Normal,
                    Limitation = "未验证：需要宿主提供音频缓冲与实时线程。",
                    Supports = ["处理音频缓冲并输出结果"],
                    DoesNotSupport = ["离线批量渲染（需宿主提供离线模式）"],
                    ExternalDependencies = ["vst3-host", "realtime-audio-thread"],
                    RequiresUserConfirmation = false,
                    Stability = AutomationStability.Unknown,
                },
            };

            var locations = new List<ToolLocation>
            {
                new()
                {
                    Path = candidate,
                    Form = isBundle ? "bundle" : "dll",
                    Exists = true,
                    SizeBytes = isBundle ? null : facts?.SizeBytes,
                    Source = "vst3:scan-root",
                    LastSeenAt = DateTimeOffset.UtcNow,
                },
            };

            if (isBundle && binary is not null)
            {
                locations.Add(new ToolLocation
                {
                    Path = binary,
                    Form = "dll",
                    Exists = File.Exists(binary),
                    SizeBytes = facts?.SizeBytes,
                    Source = "vst3:contents-binary",
                    LastSeenAt = DateTimeOffset.UtcNow,
                });
            }

            var compatibility = new List<string> { "format:vst3" };
            if (facts is { IsValidPe: true })
            {
                compatibility.Add($"binary:{facts.Machine}");
            }

            var limitations = new List<string>();
            if (moduleInfo is null)
            {
                limitations.Add("缺少 moduleinfo.json：厂商/版本来自二进制版本资源或文件名，可靠度较低。");
            }

            if (!exportsFactory)
            {
                limitations.Add("二进制未找到 GetPluginFactory 导出，可能不是标准 VST3 模块。");
            }

            if (facts is null || !facts.IsValidPe)
            {
                limitations.Add("未找到可解析的插件二进制（bundle 内可能只有资源文件）。");
            }
            else if (!facts.MatchesHost)
            {
                limitations.Add($"插件架构为 {facts.Machine}，与本机不一致，理论上无法加载。");
            }

            limitations.Add("加载/参数/音频处理三级验证尚未实现，当前只到识别级。");

            return new ToolRecord
            {
                ToolId = toolId,
                Name = name,
                Kind = ToolKind.Vst3Plugin,
                Version = version,
                Vendor = vendor,
                InstallPath = isBundle ? candidate : Path.GetDirectoryName(candidate),
                ExecutablePath = binary,
                Description = moduleInfo is null ? null : "VST3 插件（模块清单可用于参数与类别查询）",
                Locations = locations,
                Capabilities = capabilities,
                Dependencies = ["vst3-host"],
                Compatibility = compatibility,
                State = ToolState.Active,
                Level = level,
                Risk = RiskLevel.Normal,
                Limitations = limitations,
                Tags = ReadCategories(moduleInfo),
                FirstSeenAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
                LastVerifiedAt = level >= VerificationLevel.Identified ? DateTimeOffset.UtcNow : null,
                LastVerificationNote = note,
                Evidence = new JsonObject
                {
                    ["cid"] = cid,
                    ["moduleInfoPresent"] = moduleInfo is not null,
                    ["exportsPluginFactory"] = exportsFactory,
                    ["bundle"] = isBundle,
                    ["binaryArchitecture"] = facts?.Machine,
                    ["probeAllowed"] = allowProbe,
                },
                ContentSignature = options.ComputeSignatures && binary is not null
                    ? PeInspector.ContentSignature(binary)
                    : null,
            };
        }
        catch (Exception ex)
        {
            errors.Add($"{candidate}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// bundle 内的真实二进制。优先 x86_64-win，其次 x86-win。
    /// 只看这两层：VST3 规范就这么放，不猜别的位置。
    /// </summary>
    private static string? FindBinary(string bundle)
    {
        foreach (var arch in new[] { "x86_64-win", "x86-win", "arm64-win" })
        {
            var directory = Path.Combine(bundle, "Contents", arch);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            try
            {
                var binary = Directory.EnumerateFiles(directory, "*.vst3").FirstOrDefault()
                             ?? Directory.EnumerateFiles(directory, "*.dll").FirstOrDefault();
                if (binary is not null)
                {
                    return binary;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 单个 bundle 读不了不影响其它插件
            }
        }

        return null;
    }

    private static (VerificationLevel Level, string Note) DetermineLevel(
        JsonObject? moduleInfo, PeFacts? facts, string? declaredVendor, string? declaredName,
        bool exportsFactory, bool isBundle)
    {
        if (moduleInfo is null)
        {
            // 没有 moduleinfo.json 时，用"bundle 结构 + 导出表里有 GetPluginFactory"作为
            // 两条独立证据：前者说明按 VST3 规范安装，后者说明二进制真的是 VST3 插件。
            if (facts is { IsValidPe: true, MatchesHost: true } && exportsFactory)
            {
                return (VerificationLevel.Verified,
                    isBundle
                        ? "bundle 结构完整，且插件二进制导出了 GetPluginFactory 入口；元数据来自二进制版本资源。"
                        : "插件二进制导出 GetPluginFactory 入口；元数据来自二进制版本资源。");
            }

            return (VerificationLevel.Identified, "仅从二进制/文件名识别，无模块清单可对照。");
        }

        if (facts is not { IsValidPe: true })
        {
            return (VerificationLevel.Identified, "模块清单可读，但未找到可解析的插件二进制。");
        }

        if (!facts.MatchesHost)
        {
            return (VerificationLevel.Identified,
                $"模块清单可读，但二进制架构 {facts.Machine} 与本机不一致。");
        }

        // 两条独立证据：插件自述（moduleinfo.json）与二进制版本资源是否一致。
        var vendorAgrees = declaredVendor is not null
                           && facts.CompanyName is not null
                           && declaredVendor.Contains(facts.CompanyName, StringComparison.OrdinalIgnoreCase)
                           || (declaredVendor is not null && facts.CompanyName is not null
                               && facts.CompanyName.Contains(declaredVendor, StringComparison.OrdinalIgnoreCase));

        var nameAgrees = declaredName is not null
                         && facts.ProductName is not null
                         && (declaredName.Contains(facts.ProductName, StringComparison.OrdinalIgnoreCase)
                             || facts.ProductName.Contains(declaredName, StringComparison.OrdinalIgnoreCase));

        if (vendorAgrees || nameAgrees)
        {
            return (VerificationLevel.Verified,
                "模块清单与二进制版本资源互相印证（厂商或产品名一致）。");
        }

        return (VerificationLevel.Identified,
            "模块清单可读，但二进制没有可对照的版本资源，无法交叉印证。");
    }

    private static string? ReadFirstCid(JsonObject? moduleInfo)
    {
        if (moduleInfo?["Classes"] is not JsonArray classes)
        {
            return null;
        }

        foreach (var item in classes)
        {
            if (item?["CID"]?.GetValue<string>() is { Length: > 0 } cid)
            {
                return cid;
            }
        }

        return null;
    }

    private static IReadOnlyList<string> ReadCategories(JsonObject? moduleInfo)
    {
        var tags = new List<string>();
        if (moduleInfo?["Classes"] is not JsonArray classes)
        {
            return tags;
        }

        foreach (var item in classes)
        {
            if (item?["Sub Categories"] is JsonArray subCategories)
            {
                foreach (var category in subCategories)
                {
                    if (category?.GetValue<string>() is { Length: > 0 } value && !tags.Contains(value))
                    {
                        tags.Add(value);
                    }
                }
            }
        }

        return tags;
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
