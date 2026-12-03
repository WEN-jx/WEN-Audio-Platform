using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 已安装软件扫描器：读注册表 Uninstall 项（HKLM 64 / HKLM 32 / HKCU 三个视图）。
///
/// 过滤原则：Uninstall 项里混着大量"更新补丁""运行时组件""系统组件"，
/// 它们不是用户认知里的"软件"。全部登记只会把说明书变成注册表转储。
/// 因此显式排除：SystemComponent=1、补丁（ParentKeyName）、KB 补丁、
/// Update for / Security Update 条目、空的 DisplayName。
/// </summary>
public sealed class PcSoftwareScanner : IToolScanner, IIncrementalScanner
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.Application];

    public string Name => "pc-software";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context)
    {
        // 子键数 + 最新写入时间：装/卸改数量，**就地升级改写入时间**。
        // 只数数量会把"版本升级"漏掉——那正是要发现的变化。
        var total = 0;
        long latest = 0;

        foreach (var (hive, view) in new[]
                 {
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry64),
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry32),
                     (RegistryHiveKind.CurrentUser, RegistryViewKind.Registry64),
                 })
        {
            var (count, ticks) = NativeRegistry.SubKeyActivity(hive, UninstallKey, view);
            total += count;
            if (ticks > latest)
            {
                latest = ticks;
            }
        }

        yield return ("pc-software@uninstall", $"keys:{total}:{latest}");
    }

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        // 定向扫描（只扫指定目录）时不查注册表：没有任何要补充的信息。
        if (!context.Options.ScanRegistry || !context.Options.StandardRootsEnabled)
        {
            return Task.FromResult(new ScanOutcome());
        }

        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var (hive, view, label) in new[]
                 {
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry64, "hklm64"),
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry32, "hklm32"),
                     (RegistryHiveKind.CurrentUser, RegistryViewKind.Registry64, "hkcu"),
                 })
        {
            try
            {
                Collect(hive, view, label, tools);
            }
            catch (Exception ex)
            {
                errors.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    private static void Collect(
        RegistryHiveKind hive, RegistryViewKind view, string label, Dictionary<string, ToolRecord> target)
    {
        foreach (var subKeyName in NativeRegistry.EnumSubKeys(hive, UninstallKey, view))
        {
            var path = $@"{UninstallKey}\{subKeyName}";
            var values = NativeRegistry.ReadValues(hive, path, view);

            var displayName = values.GetValueOrDefault("DisplayName") as string;
            if (string.IsNullOrWhiteSpace(displayName) || !IsRealProduct(values, displayName))
            {
                continue;
            }

            var version = values.GetValueOrDefault("DisplayVersion") as string;
            var publisher = values.GetValueOrDefault("Publisher") as string;
            var installLocation = CleanPath(values.GetValueOrDefault("InstallLocation") as string);
            var icon = values.GetValueOrDefault("DisplayIcon") as string;
            var uninstall = values.GetValueOrDefault("UninstallString") as string;
            var productCode = subKeyName.StartsWith('{') ? subKeyName : null;

            var executable = ExtractExecutable(icon);
            var toolId = ToolIdentity.ForApplication(displayName, publisher, productCode);

            var facts = executable is not null ? PeInspector.Inspect(executable) : null;

            var capabilities = new List<ToolCapability>
            {
                new()
                {
                    CapabilityId = "query",
                    Name = "查询安装信息",
                    Description = "读取安装路径、版本与厂商，不启动程序。",
                    Category = "query",
                    Outputs = ["json"],
                    Invocation = InvocationKind.FileInterface,
                    Level = VerificationLevel.Identified,
                    Risk = RiskLevel.ReadOnly,
                    Supports = ["读取安装路径", "读取版本与厂商"],
                    DoesNotSupport = ["读取软件内部状态"],
                    Stability = AutomationStability.Stable,
                },
            };

            if (executable is not null)
            {
                capabilities.Add(new ToolCapability
                {
                    CapabilityId = "launch",
                    Name = "启动程序",
                    Description = "可以按可执行文件路径启动该软件。",
                    Category = "operation",
                    Inputs = [new ToolParameter { Name = "args", Type = "string", Required = false, Description = "命令行参数（未验证是否被接受）" }],
                    Outputs = ["process"],
                    Invocation = InvocationKind.CommandLine,
                    InvocationHint = executable,
                    Level = VerificationLevel.Identified,
                    Risk = RiskLevel.Normal,
                    Limitation = "仅确认可执行文件存在，未验证软件是否接受命令行参数。",
                    Supports = ["启动软件"],
                    DoesNotSupport = ["确认启动后是否阻塞", "确认是否需要登录/授权"],
                    RequiresUserConfirmation = true,
                    RequiresHumanAction = !(facts?.IsConsoleApp ?? false),
                    ExternalDependencies = ["desktop-session"],
                    Stability = AutomationStability.Unknown,
                });

                // GUI 软件的"能不能自动化"必须单独说清楚：不能因为"能启动"就说"能控制"。
                var signals = DetectAutomationSignals(installLocation, executable, facts?.IsConsoleApp ?? false);
                capabilities.Add(new ToolCapability
                {
                    CapabilityId = "gui-automation",
                    Name = "界面自动化",
                    Description = signals.Count > 0
                        ? "探测到可能的自动化入口，但尚未实测。"
                        : "未探测到任何自动化入口。",
                    Category = "automation",
                    Outputs = ["ui-state"],
                    Invocation = signals.Contains("com-type-library") ? InvocationKind.Library : InvocationKind.GuiAutomation,
                    Level = VerificationLevel.Discovered,
                    Risk = RiskLevel.Reversible,
                    Supports = signals.Count > 0 ? ["可能可通过脚本/COM/界面自动化驱动（未实测）"] : [],
                    DoesNotSupport = ["无人值守的界面自动化（未实测）"],
                    RequiresUserConfirmation = true,
                    RequiresHumanAction = !signals.Contains("com-type-library"),
                    ExternalDependencies = ["desktop-session"],
                    Stability = signals.Count > 0 ? AutomationStability.Unknown : AutomationStability.Absent,
                    Limitation = signals.Count > 0
                        ? $"仅有弱信号：{string.Join("、", signals)}；未做实测，不要当成可自动化。"
                        : "扫描期间不启动软件，因此无法确认是否存在 UI 自动化接口。",
                });
            }

            if (!string.IsNullOrWhiteSpace(uninstall))
            {
                capabilities.Add(new ToolCapability
                {
                    CapabilityId = "uninstall",
                    Name = "卸载",
                    Description = "调用注册表登记的卸载命令。",
                    Category = "operation",
                    Outputs = ["none"],
                    Invocation = InvocationKind.CommandLine,
                    InvocationHint = uninstall,
                    Level = VerificationLevel.Identified,
                    Risk = RiskLevel.Irreversible,
                    Limitation = "会移除软件与其配置，不可撤销；Agent 不得在未经用户确认时调用。",
                    Supports = ["卸载该软件"],
                    DoesNotSupport = ["撤销卸载"],
                    RequiresUserConfirmation = true,
                    RequiresHumanAction = true,
                    MayIncurCost = true,
                    Stability = AutomationStability.Absent,
                });
            }

            var locations = new List<ToolLocation>();
            if (installLocation is not null)
            {
                locations.Add(new ToolLocation
                {
                    Path = installLocation,
                    Form = "directory",
                    Exists = SafeDirectoryExists(installLocation),
                    Source = $"registry:uninstall-{label}",
                    LastSeenAt = DateTimeOffset.UtcNow,
                });
            }

            if (executable is not null)
            {
                locations.Add(new ToolLocation
                {
                    Path = executable,
                    Form = "exe",
                    Exists = File.Exists(executable),
                    SizeBytes = facts?.SizeBytes,
                    Source = $"registry:displayIcon-{label}",
                    LastSeenAt = DateTimeOffset.UtcNow,
                });
            }

            if (locations.Count == 0)
            {
                locations.Add(new ToolLocation
                {
                    Path = $@"registry:HKLM\{path}",
                    Form = "registry",
                    Exists = true,
                    Source = $"registry:uninstall-{label}",
                    LastSeenAt = DateTimeOffset.UtcNow,
                });
            }

            // 两条独立证据：注册表声称装在 X，文件系统在 X 确实找到了可执行文件。
            var verified = installLocation is not null
                           && SafeDirectoryExists(installLocation)
                           && executable is not null
                           && File.Exists(executable);

            // 注册表说装了、但登记的文件系统路径一个都不在：多半是卸载残留（或盘没插）。
            // 这种情况不能报 Active——那是"确认存在"，与事实相反。交给人看一眼最稳。
            var fileLocations = locations.Where(l => l.Form != "registry").ToList();
            var looksLikeLeftover = fileLocations.Count > 0 && fileLocations.All(l => !l.Exists);

            var compatibility = new List<string> { "platform:windows" };
            if (facts is { IsValidPe: true })
            {
                compatibility.Add($"binary:{facts.Machine}");
            }

            var record = new ToolRecord
            {
                ToolId = toolId,
                Name = displayName,
                Kind = ToolKind.Application,
                Version = version,
                Vendor = publisher,
                InstallPath = installLocation,
                ExecutablePath = executable,
                Description = facts?.FileDescription,
                Locations = locations,
                Capabilities = capabilities,
                Dependencies = [],
                Compatibility = compatibility,
                State = looksLikeLeftover ? ToolState.NeedsReview : ToolState.Active,
                Level = verified ? VerificationLevel.Verified : VerificationLevel.Identified,
                Risk = RiskLevel.Irreversible, // 含卸载能力，整体按最高风险标注
                Limitations = BuildLimitations(executable, looksLikeLeftover),
                Tags = [label],
                FirstSeenAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
                LastVerifiedAt = verified ? DateTimeOffset.UtcNow : null,
                LastVerificationNote = verified
                    ? "注册表安装路径存在，且其内可执行文件可读。"
                    : looksLikeLeftover
                        ? "注册表有登记，但登记的文件系统路径均不存在（疑似卸载残留）。"
                        : "仅读取注册表登记信息，未做文件级印证。",
                Evidence = new JsonObject
                {
                    ["registryKey"] = $"{hive}\\{path}",
                    ["view"] = view.ToString(),
                    ["displayIcon"] = icon,
                    ["uninstallString"] = uninstall,
                    ["productCode"] = productCode,
                },
                ContentSignature = null,
            };

            if (target.TryGetValue(toolId, out var existing))
            {
                // 同一产品在 32/64 视图各登记一次：合并位置，不产生重复条目。
                var merged = existing with
                {
                    Locations = existing.Locations
                        .Concat(record.Locations)
                        .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                        .Select(g => g.First())
                        .ToList(),
                    Level = existing.Level >= record.Level ? existing.Level : record.Level,
                    Tags = existing.Tags.Union(record.Tags).ToList(),
                    Version = existing.Version ?? record.Version,
                    InstallPath = existing.InstallPath ?? record.InstallPath,
                    ExecutablePath = existing.ExecutablePath ?? record.ExecutablePath,
                };
                target[toolId] = merged;
                continue;
            }

            target[toolId] = record;
        }
    }

    /// <summary>
    /// 自动化的"弱信号"探测。**不启动任何程序**，只看静态线索：
    /// 控制台子系统、安装目录里的 COM 类型库、App Paths 注册。
    ///
    /// 有信号 ≠ 能自动化。所以这里只产出"可能"，等级一律停在 Discovered，
    /// 并在 Limitation 里写明"未实测"。要真正确认必须实际驱动一次。
    /// </summary>
    internal static IReadOnlyList<string> DetectAutomationSignals(
        string? installLocation, string? executable, bool isConsoleApp)
    {
        var signals = new List<string>();

        if (isConsoleApp)
        {
            signals.Add("console-subsystem");
        }

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            try
            {
                if (Directory.Exists(installLocation) &&
                    Directory.EnumerateFiles(installLocation, "*.tlb", SearchOption.TopDirectoryOnly).Any())
                {
                    signals.Add("com-type-library");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 目录读不了就不算信号
            }
        }

        if (!string.IsNullOrWhiteSpace(executable))
        {
            var fileName = Path.GetFileName(executable);
            if (NativeRegistry.KeyExists(
                    RegistryHiveKind.LocalMachine,
                    $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{fileName}",
                    RegistryViewKind.Registry64))
            {
                signals.Add("app-paths-registered");
            }
        }

        return signals;
    }

    private static IReadOnlyList<string> BuildLimitations(string? executable, bool looksLikeLeftover)
    {
        var limitations = new List<string>();
        if (executable is null)
        {
            limitations.Add("注册表未登记可执行文件，只能确认软件存在，无法定位启动入口。");
        }

        if (looksLikeLeftover)
        {
            limitations.Add("登记的文件系统路径均不存在，可能是卸载残留或所在磁盘未连接，需人工确认。");
        }

        return limitations;
    }

    /// <summary>判断 Uninstall 项是不是用户认知里的"一个软件"。</summary>
    internal static bool IsRealProduct(IReadOnlyDictionary<string, object?> values, string displayName)
    {
        if (values.GetValueOrDefault("SystemComponent") is int systemComponent && systemComponent == 1)
        {
            return false;
        }

        // 补丁/更新项挂在父产品下，不是独立软件。
        if (values.ContainsKey("ParentKeyName"))
        {
            return false;
        }

        if (values.GetValueOrDefault("ReleaseType") is string releaseType &&
            releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (displayName.StartsWith("KB", StringComparison.OrdinalIgnoreCase) &&
            displayName.Length > 2 && char.IsDigit(displayName[2]))
        {
            return false;
        }

        return !displayName.Contains("Update for ", StringComparison.OrdinalIgnoreCase) &&
               !displayName.Contains("Security Update", StringComparison.OrdinalIgnoreCase) &&
               !displayName.Contains("Hotfix for ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>DisplayIcon 形如 `"C:\App\app.exe",0` 或 `C:\App\app.exe`。</summary>
    internal static string? ExtractExecutable(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
        {
            return null;
        }

        var value = displayIcon.Trim();

        // 逗号在引号外才是图标索引分隔符
        var lastQuote = value.LastIndexOf('"');
        var comma = value.LastIndexOf(',');
        if (comma > 0 && comma > lastQuote)
        {
            value = value[..comma];
        }

        value = value.Trim().Trim('"');

        if (!value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return value;
    }

    private static string? CleanPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var value = path.Trim().Trim('"').Trim();
        return value.Length == 0 ? null : value;
    }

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
