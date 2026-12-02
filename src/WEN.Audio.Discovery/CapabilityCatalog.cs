using System.Diagnostics;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace WEN.Audio.Discovery;

/// <summary>
/// 本机能力目录：发现 → 登记 → 验证 → 对外读取。
///
/// 这是 Platform 的"说明书"部分。它不执行工具、不转发调用：
/// 别的 WEN 软件来这里查"本机有什么能力、怎么用、风险多大"，
/// 真正的调用由各自模块按说明书里的入口自己做。
///
/// 并发约束：同一时刻只允许一轮扫描（文件系统遍历对磁盘有实际压力，
/// 两个应用同时触发扫描没有意义还会互相拖慢），后来的请求排队。
/// </summary>
public sealed class CapabilityCatalog
{
    private readonly PlatformDatabase _database;
    private readonly CapabilityStore _store = new();
    private readonly IReadOnlyList<IToolScanner> _scanners;
    private readonly SemaphoreSlim _scanGate = new(1, 1);

    public CapabilityCatalog(PlatformDatabase database, IEnumerable<IToolScanner>? scanners = null)
    {
        _database = database;
        _scanners = scanners?.ToList() ??
        [
            new PcSoftwareScanner(),
            new Vst3Scanner(),
            new Vst2Scanner(),
            new LocalModelScanner(),
            new SdkScanner(),
            new PresetScanner(),
            new SampleLibraryScanner(),
            new CliToolScanner(),
        ];
    }

    public IReadOnlyList<string> ScannerNames => _scanners.Select(s => s.Name).ToList();

    // ---------------- 发现 ----------------

    public async Task<DiscoverySummary> DiscoverAsync(DiscoveryRequest request, CancellationToken ct = default)
    {
        await _scanGate.WaitAsync(ct);
        try
        {
            return await DiscoverCoreAsync(request, ct);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async Task<DiscoverySummary> DiscoverCoreAsync(DiscoveryRequest request, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;

        var options = request.RootsOnly
            ? new DiscoveryOptions
            {
                ScanRegistry = false,
                ScanPath = false,
                StandardRootsEnabled = false,
                Vst3Roots = [],
                Vst2Roots = [],
                ModelRoots = [],
                PresetRoots = [],
                LibraryRoots = [],
                ExtraRoots = request.ExtraRoots,
                ComputeSignatures = request.Deep,
            }
            : new DiscoveryOptions
            {
                ExtraRoots = request.ExtraRoots,
                ComputeSignatures = request.Deep,
            };

        var context = new ScanContext
        {
            Options = options,
            Deep = request.Deep,
            AllowProcessProbe = request.AllowProcessProbe,
            Cancellation = ct,
        };

        var selected = _scanners
            .Where(s => request.Kinds.Count == 0 || s.Kinds.Any(request.Kinds.Contains))
            .ToList();

        var scannedKinds = selected.SelectMany(s => s.Kinds).Distinct().ToList();
        var found = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var scanner in selected)
        {
            if (ct.IsCancellationRequested)
            {
                errors.Add("scan cancelled by caller");
                break;
            }

            try
            {
                var outcome = await scanner.ScanAsync(context);
                errors.AddRange(outcome.Errors.Select(e => $"[{scanner.Name}] {e}"));

                foreach (var tool in outcome.Tools)
                {
                    if (!found.TryGetValue(tool.ToolId, out var existing))
                    {
                        found[tool.ToolId] = tool;
                        continue;
                    }

                    // 同一工具被多个扫描器命中（例如软件目录里也有插件）：
                    // 保留先到的类型归属，合并位置，不覆盖更丰富的元数据。
                    found[tool.ToolId] = existing with
                    {
                        Locations = existing.Locations
                            .Concat(tool.Locations)
                            .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                            .Select(g => g.First())
                            .ToList(),
                    };
                }
            }
            catch (Exception ex)
            {
                errors.Add($"[{scanner.Name}] scanner failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        var now = DateTimeOffset.UtcNow;
        var summary = await _database.WriteAsync(async ctx =>
        {
            var existing = (await _store.LoadAllAsync(ctx.Connection))
                .ToDictionary(t => t.ToolId, StringComparer.Ordinal);

            int added = 0, updated = 0, unchanged = 0;

            foreach (var (toolId, tool) in found)
            {
                var firstSeen = existing.TryGetValue(toolId, out var previous)
                    ? previous.FirstSeenAt ?? now
                    : now;

                // 不强行覆盖 State：扫描器有权把它标成 NeedsReview
                //（例如注册表有登记但文件系统路径全都不在，那是卸载残留，不是"确认存在"）。
                var record = tool with
                {
                    FirstSeenAt = firstSeen,
                    LastSeenAt = now,
                };

                if (previous is null)
                {
                    added++;
                }
                else if (HasChanged(previous, record))
                {
                    updated++;
                }
                else
                {
                    unchanged++;
                }

                await _store.UpsertAsync(ctx, record);
            }

            // 只对本轮真正扫过的类型做"消失"判定。
            var missing = existing.Values
                .Where(t => scannedKinds.Contains(t.Kind))
                .Where(t => !found.ContainsKey(t.ToolId))
                .Where(t => t.State != ToolState.Missing)
                .Select(t => t.ToolId)
                .ToList();

            if (missing.Count > 0)
            {
                await _store.MarkMissingAsync(ctx, missing);
            }

            var byKind = found.Values
                .GroupBy(t => t.Kind.ToString())
                .ToDictionary(g => g.Key, g => g.Count());

            var result = new DiscoverySummary
            {
                RunId = $"run-{now:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24],
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                TotalFound = found.Count,
                Added = added,
                Updated = updated,
                Unchanged = unchanged,
                Missing = missing.Count,
                ByKind = byKind,
                // 同一个无权限目录会被多个扩展名/多轮遍历重复命中，去重后再报。
                Errors = errors.Distinct(StringComparer.Ordinal).ToList(),
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
            };

            await _store.RecordRunAsync(ctx, result);
            return result;
        }, ct);

        return summary;
    }

    /// <summary>
    /// 是否算"变了"。只看会影响说明书解读的字段：
    /// 版本、厂商、路径、等级、能力集合。位置列表顺序变化不算变化。
    /// </summary>
    private static bool HasChanged(ToolRecord previous, ToolRecord current)
    {
        if (previous.State != ToolState.Active ||
            !string.Equals(previous.Version, current.Version, StringComparison.Ordinal) ||
            !string.Equals(previous.Vendor, current.Vendor, StringComparison.Ordinal) ||
            !string.Equals(previous.InstallPath, current.InstallPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.ExecutablePath, current.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
            previous.Level != current.Level ||
            previous.Capabilities.Count != current.Capabilities.Count)
        {
            return true;
        }

        var previousPaths = previous.Locations.Select(l => l.Path.ToLowerInvariant()).Order().ToList();
        var currentPaths = current.Locations.Select(l => l.Path.ToLowerInvariant()).Order().ToList();
        return !previousPaths.SequenceEqual(currentPaths);
    }

    // ---------------- 读取 ----------------

    public Task<IReadOnlyList<ToolRecord>> ListAsync(ToolQuery query, CancellationToken ct = default) =>
        _database.ReadAsync(conn => _store.QueryAsync(conn, query), ct);

    public Task<ToolRecord?> GetAsync(string toolId, CancellationToken ct = default) =>
        _database.ReadAsync(conn => _store.GetAsync(conn, toolId), ct);

    public async Task<ToolCatalogDocument> ExportAsync(ToolQuery query, CancellationToken ct = default)
    {
        var tools = await _database.ReadAsync(conn => _store.QueryAsync(conn, query), ct);

        var stats = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in tools.GroupBy(t => "kind:" + t.Kind))
        {
            stats[group.Key] = group.Count();
        }

        foreach (var group in tools.GroupBy(t => "level:" + t.Level))
        {
            stats[group.Key] = group.Count();
        }

        return new ToolCatalogDocument
        {
            SchemaVersion = "1.0",
            GeneratedAt = DateTimeOffset.UtcNow,
            HostVersion = ProtocolVersions.Host,
            ProtocolVersion = ProtocolVersions.Current,
            MachineName = Environment.MachineName,
            ToolCount = tools.Count,
            Tools = tools,
            Statistics = stats,
            Caveats = BuildCaveats(tools),
        };
    }

    /// <summary>
    /// 导出时必须自带的"我们不知道什么"。这不是免责声明，是给下游做决策用的：
    /// Sound Designer 看到这条才知道不能假设插件能自动控制。
    /// </summary>
    private static IReadOnlyList<string> BuildCaveats(IReadOnlyList<ToolRecord> tools)
    {
        var caveats = new List<string>
        {
            "VST3/VST2 的加载、参数读取、音频处理三级验证尚未实现（需要原生插件宿主进程）。",
            "已登记不等于可自动控制：只有 level 达到 invocable 的条目才确认有非 GUI 调用入口。",
            "音源库依赖标准库描述文件（.nicnt 等）；非标准安装目录需通过 extraRoots 指定。",
            "预设按目录登记，单个预设文件不单独成条。",
        };

        var notInvocable = tools.Count(t => t.Level < VerificationLevel.Invocable);
        if (notInvocable > 0)
        {
            caveats.Add($"本轮 {tools.Count} 个条目中有 {notInvocable} 个尚未达到可调用级。");
        }

        var missing = tools.Count(t => t.State == ToolState.Missing);
        if (missing > 0)
        {
            caveats.Add($"有 {missing} 个条目在最近一次扫描中未找到，状态标为 missing（未删除记录）。");
        }

        return caveats;
    }

    // ---------------- 验证 ----------------

    /// <summary>
    /// 重新验证：不重扫全盘，只针对指定工具复核"位置是否还在、证据是否还成立"。
    /// 等级**只会保持或下降**，除非这次真的取得了新证据（例如 CLI 探测成功）。
    /// 绝不允许"验证一下就把等级抬高"。
    /// </summary>
    public async Task<IReadOnlyList<ToolVerificationResult>> VerifyAsync(
        IReadOnlyList<string>? toolIds, bool allowProcessProbe, CancellationToken ct = default)
    {
        var targets = toolIds is { Count: > 0 }
            ? await _database.ReadAsync(async conn =>
            {
                var list = new List<ToolRecord>();
                foreach (var id in toolIds)
                {
                    if (await _store.GetAsync(conn, id) is { } tool)
                    {
                        list.Add(tool);
                    }
                }

                return (IReadOnlyList<ToolRecord>)list;
            }, ct)
            : await _database.ReadAsync(conn => _store.LoadAllAsync(conn), ct);

        var results = new List<ToolVerificationResult>();

        await _database.WriteAsync(async ctx =>
        {
            foreach (var tool in targets)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                var (updated, note, changed) = Recheck(tool, allowProcessProbe);
                await _store.UpsertAsync(ctx, updated);

                if (changed)
                {
                    await _store.AppendVerificationAsync(ctx, updated.ToolId, updated.Level, note, null);
                }

                results.Add(new ToolVerificationResult
                {
                    ToolId = updated.ToolId,
                    Name = updated.Name,
                    PreviousLevel = tool.Level,
                    Level = updated.Level,
                    State = updated.State,
                    Note = note,
                    Changed = changed,
                });
            }
        }, ct);

        return results;
    }

    private static (ToolRecord Updated, string Note, bool Changed) Recheck(ToolRecord tool, bool allowProcessProbe)
    {
        var refreshed = tool.Locations.Select(location => location with
        {
            Exists = Exists(location),
        }).ToList();

        var anyExists = refreshed.Any(l => l.Exists);
        var now = DateTimeOffset.UtcNow;

        if (!anyExists)
        {
            return (tool with
            {
                State = ToolState.Missing,
                Locations = refreshed,
                LastVerificationNote = "复核：所有已知位置均不存在。",
            }, "所有已知位置均不存在。", tool.State != ToolState.Missing);
        }

        // CLI 且允许探测：这是唯一能真正提高等级的路径（新证据）。
        if (allowProcessProbe && tool is { Kind: ToolKind.CliTool, ExecutablePath: not null } &&
            File.Exists(tool.ExecutablePath))
        {
            var (level, note) = CliProbe.Probe(tool.ExecutablePath);
            if (level > tool.Level)
            {
                var capabilities = tool.Capabilities
                    .Select(c => c.CapabilityId == "run" ? c with { Level = level } : c)
                    .ToList();

                return (tool with
                {
                    State = ToolState.Active,
                    Locations = refreshed,
                    Level = level,
                    Capabilities = capabilities,
                    LastVerifiedAt = now,
                    LastVerificationNote = note,
                }, note, true);
            }
        }

        var note2 = tool.Level >= VerificationLevel.Invocable
            ? "复核：位置存在，调用入口仍可定位。"
            : "复核：位置存在；等级未提升（本轮没有取得更高等级的新证据）。";

        return (tool with
        {
            State = ToolState.Active,
            Locations = refreshed,
            LastVerifiedAt = now,
            LastVerificationNote = note2,
        }, note2, tool.State != ToolState.Active);
    }

    private static bool Exists(ToolLocation location)
    {
        try
        {
            return location.Form == "registry"
                ? true
                : File.Exists(location.Path) || Directory.Exists(location.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
