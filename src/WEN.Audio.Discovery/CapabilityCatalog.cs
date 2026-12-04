using System.Diagnostics;
using System.Text.Json.Nodes;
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
    private readonly ScanStateStore _scanState = new();
    private readonly ScanChangeStore _changes = new();
    private readonly LibraryRootStore _roots = new();
    private readonly PluginProbeStore _probes = new();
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
            new SampleLibraryScanner(),
            new MachineAudioAndDbScanner(),
            new LocalModelScanner(),
            new SdkScanner(),
            new PresetScanner(),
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

        var libraryRoots = await ResolveLibraryRootsAsync(request, ct);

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
                LibraryRoots = libraryRoots,
                ExtraRoots = request.ExtraRoots,
                ComputeSignatures = request.Deep,
            }
            : new DiscoveryOptions
            {
                LibraryRoots = libraryRoots,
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

        // 增量判定：先算每个扫描器的作用域签名，和上一轮比对。
        // 目录没动过就整块跳过——这是"扫描要轻"的唯一实质手段。
        var storedSignatures = request.Incremental
            ? await _database.ReadAsync(conn => _scanState.GetAllSignaturesAsync(conn), ct)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var toRun = new List<IToolScanner>();
        var skippedScopes = new List<string>();

        foreach (var scanner in selected)
        {
            if (request.Incremental && scanner is IIncrementalScanner incremental)
            {
                var scopes = incremental.GetScopes(context).ToList();
                var unchanged = scopes.Count > 0 && scopes.All(s =>
                    storedSignatures.TryGetValue(s.Scope, out var previous) &&
                    string.Equals(previous, s.Signature, StringComparison.Ordinal));

                if (unchanged)
                {
                    skippedScopes.AddRange(scopes.Select(s => s.Scope));
                    continue;
                }
            }

            toRun.Add(scanner);
        }

        // 被跳过的扫描器：它的类型本轮不参与"消失"判定（否则会把旧记录全标 Missing）。
        var scannedKinds = toRun.SelectMany(s => s.Kinds).Distinct().ToList();
        var skippedKinds = selected.Except(toRun).SelectMany(s => s.Kinds).Distinct().ToList();

        var found = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();
        var newSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 快照只读一次：既用于给"跳过的扫描器"垫底，也用于差异比对。
        var snapshot = await _database.ReadAsync(conn => _store.LoadAllAsync(conn), ct);

        // 跳过的扫描器直接复用库里记录。
        // 否则 summary 会显示"本轮发现 0 条"，把"没变化"说成"什么都没有"。
        foreach (var tool in snapshot.Where(t => skippedKinds.Contains(t.Kind)))
        {
            found[tool.ToolId] = tool;
        }

        foreach (var scanner in toRun)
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

                    found[tool.ToolId] = existing with
                    {
                        Locations = existing.Locations
                            .Concat(tool.Locations)
                            .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
                            .Select(g => g.First())
                            .ToList(),
                    };
                }

                if (scanner is IIncrementalScanner scoped)
                {
                    foreach (var (scope, signature) in scoped.GetScopes(context))
                    {
                        newSignatures[scope] = signature;
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"[{scanner.Name}] scanner failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        var now = DateTimeOffset.UtcNow;
        return await _database.WriteAsync(async ctx =>
        {
            var existing = snapshot.ToDictionary(t => t.ToolId, StringComparer.Ordinal);

            int added = 0, updated = 0, unchanged = 0, moved = 0, restored = 0;
            var changeLog = new List<ScanChange>();
            var runId = $"run-{now:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24];

            foreach (var (toolId, tool) in found)
            {
                var firstSeen = existing.TryGetValue(toolId, out var previous)
                    ? previous.FirstSeenAt ?? now
                    : now;

                // 位置历史：旧路径不丢。用户问"这插件以前装哪了"要答得出来。
                var locations = MergeLocationHistory(previous, tool);

                var record = tool with
                {
                    FirstSeenAt = firstSeen,
                    LastSeenAt = now,
                    Locations = locations,
                };

                if (previous is null)
                {
                    added++;
                    changeLog.Add(Change(runId, record, ScanChangeKind.Added, "首次发现"));
                }
                else if (previous.State is ToolState.Missing)
                {
                    restored++;
                    changeLog.Add(Change(runId, record, ScanChangeKind.Restored, "重新出现"));
                }
                else if (HasMoved(previous, record))
                {
                    moved++;
                    changeLog.Add(Change(runId, record, ScanChangeKind.Moved,
                        $"路径变化：{PrimaryPath(previous)} → {PrimaryPath(record)}"));
                }
                else if (HasChanged(previous, record))
                {
                    updated++;
                    changeLog.Add(Change(runId, record, ScanChangeKind.Updated, DescribeChange(previous, record)));
                }
                else
                {
                    unchanged++;
                }

                await _store.UpsertAsync(ctx, record);
            }

            var missing = existing.Values
                .Where(t => scannedKinds.Contains(t.Kind))
                .Where(t => !found.ContainsKey(t.ToolId))
                .Where(t => t.State != ToolState.Missing)
                .Select(t => t.ToolId)
                .ToList();

            if (missing.Count > 0)
            {
                await _store.MarkMissingAsync(ctx, missing);
                foreach (var id in missing)
                {
                    changeLog.Add(Change(runId, existing[id], ScanChangeKind.Missing, "所有已知位置均不存在"));
                }
            }

            foreach (var (scope, signature) in newSignatures)
            {
                await _scanState.SetSignatureAsync(ctx, scope, signature, found.Count);
            }

            if (changeLog.Count > 0)
            {
                await _changes.AppendAsync(ctx, changeLog);
            }

            var byKind = found.Values
                .GroupBy(t => t.Kind.ToString())
                .ToDictionary(g => g.Key, g => g.Count());

            var result = new DiscoverySummary
            {
                RunId = runId,
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                TotalFound = found.Count,
                Added = added,
                Updated = updated,
                Unchanged = unchanged,
                Missing = missing.Count,
                Moved = moved,
                Restored = restored,
                Incremental = request.Incremental,
                SkippedScopes = skippedScopes,
                ByKind = byKind,
                Errors = errors.Distinct(StringComparer.Ordinal).ToList(),
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
            };

            await _store.RecordRunAsync(ctx, result);
            return result;
        }, ct);
    }

    /// <summary>
    /// 合并位置历史：本轮存在的位置标 exists=true，上一轮有、本轮没有的保留为历史（exists=false）。
    /// 上限 8 条——够回答"搬过几次"，又不至于无限膨胀。
    /// </summary>
    private static IReadOnlyList<ToolLocation> MergeLocationHistory(ToolRecord? previous, ToolRecord current)
    {
        var result = new List<ToolLocation>(current.Locations);
        if (previous is null)
        {
            return result;
        }

        var currentPaths = current.Locations.Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var historical = previous.Locations
            .Where(l => !currentPaths.Contains(l.Path))
            .Where(l => l.Form != "registry")
            .Select(l => l with { Exists = false })
            .ToList();

        if (historical.Count > 0)
        {
            result.AddRange(historical.Take(8));
        }

        return result;
    }

    private static ScanChange Change(string runId, ToolRecord tool, ScanChangeKind kind, string? detail) => new()
    {
        RunId = runId,
        ToolId = tool.ToolId,
        ToolName = tool.Name,
        Kind = kind,
        At = DateTimeOffset.UtcNow,
        Detail = detail,
    };

    private static string? PrimaryPath(ToolRecord tool) =>
        tool.Locations.FirstOrDefault(l => l.Exists)?.Path ?? tool.InstallPath;

    /// <summary>身份没变、位置变了——这是 Moved，不是 Updated。</summary>
    private static bool HasMoved(ToolRecord previous, ToolRecord current)
    {
        var before = PrimaryPath(previous);
        var after = PrimaryPath(current);
        return !string.IsNullOrEmpty(before)
               && !string.IsNullOrEmpty(after)
               && !string.Equals(before, after, StringComparison.OrdinalIgnoreCase)
               && string.Equals(previous.Version, current.Version, StringComparison.Ordinal);
    }

    private static string? DescribeChange(ToolRecord previous, ToolRecord current)
    {
        var parts = new List<string>();
        if (!string.Equals(previous.Version, current.Version, StringComparison.Ordinal))
        {
            parts.Add($"版本 {previous.Version ?? "-"} → {current.Version ?? "-"}");
        }

        if (!string.Equals(previous.Vendor, current.Vendor, StringComparison.Ordinal))
        {
            parts.Add($"厂商 {previous.Vendor ?? "-"} → {current.Vendor ?? "-"}");
        }

        if (previous.Level != current.Level)
        {
            parts.Add($"等级 {previous.Level} → {current.Level}");
        }

        if (previous.Capabilities.Count != current.Capabilities.Count)
        {
            parts.Add($"能力数 {previous.Capabilities.Count} → {current.Capabilities.Count}");
        }

        return parts.Count == 0 ? "内容变化" : string.Join("；", parts);
    }

    /// <summary>
    /// 是否算"变了"。只看会影响说明书解读的字段：
    /// 版本、厂商、路径、等级、能力集合。位置列表顺序变化不算变化。
    /// </summary>
    private static bool HasChanged(ToolRecord previous, ToolRecord current)
    {
        // 只比"状态是否变了"，不等于"必须是 Active"：
        // NeedsReview（注册表残留）每轮都还是 NeedsReview，那不是变化。
        if (previous.State != current.State ||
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
            "VST3/VST2 的加载、参数读写、音频处理三级验证由具备宿主能力的产品上报（ReportPluginProbe），" +
            "Platform 自身不加载插件。未上报的插件一律停在识别级。",
            "已登记不等于可自动控制：只有 level 达到 invocable 的条目才确认有非 GUI 调用入口。",
            "音源库依赖库描述文件；没有描述文件的内容目录单列为 sampleDirectory，两者不可混用。",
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

        var plugins = tools.Where(t => t.Kind is ToolKind.Vst3Plugin or ToolKind.Vst2Plugin).ToList();
        if (plugins.Count > 0 && plugins.All(p => p.Level < VerificationLevel.Invocable))
        {
            caveats.Add($"本机 {plugins.Count} 个插件中没有任何一个收到过宿主探测结果；" +
                        "它们的\"能否加载/能否处理音频\"目前是未知，不是\"不能\"。");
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
            var probe = CliProbe.Probe(tool.ExecutablePath);
            if (probe.Level > tool.Level)
            {
                var capabilities = tool.Capabilities
                    .Select(c => c.CapabilityId == "run"
                        ? c with { Level = probe.Level, Stability = probe.Stability }
                        : c)
                    .ToList();

                return (tool with
                {
                    State = ToolState.Active,
                    Locations = refreshed,
                    Level = probe.Level,
                    Capabilities = capabilities,
                    LastVerifiedAt = now,
                    LastVerificationNote = probe.Note,
                }, probe.Note, true);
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

    // ---------------- 音源库根目录 ----------------

    private static readonly string[] LibraryNameHints =
    [
        "音源", "音色", "采样", "音效", "素材", "样本",
        "sample", "samples", "library", "libraries", "loop", "loops", "kontakt",
    ];

    /// <summary>
    /// 解析本轮要扫的音源库根：用户配置的 + 请求里临时指定的 + 自动探测到的。
    /// 自动探测只在深度扫描时做（每次扫描都去猜别的盘没有意义）。
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolveLibraryRootsAsync(
        DiscoveryRequest request, CancellationToken ct)
    {
        var roots = new List<string>();
        roots.AddRange(request.LibraryRoots);

        if (!request.RootsOnly)
        {
            var stored = await _database.ReadAsync(conn => _roots.ListAsync(conn), ct);
            roots.AddRange(stored.Select(r => r.Path));

            if (request.Deep)
            {
                roots.AddRange(ProbeLibraryCandidates());
            }
        }

        return roots
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 自动探测：在各固定盘的根目录下找名字像"音源库/采样库"的文件夹。
    ///
    /// 为什么不全盘搜：为了找几个库去遍历上百万文件，代价完全不成比例。
    /// 只在盘根看一眼——音源盘几乎都是"盘根 + 一个内容目录"这个形状。
    /// 名字命中只是候选，是否真是库由 SampleLibraryScanner 按描述文件/内容判定。
    /// </summary>
    public static IReadOnlyList<string> ProbeLibraryCandidates()
    {
        var candidates = new List<string>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)
                {
                    continue;
                }

                foreach (var directory in Directory.EnumerateDirectories(drive.RootDirectory.FullName))
                {
                    var name = Path.GetFileName(directory);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (!LibraryNameHints.Any(hint => name.Contains(hint, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    // 名字像还不够：SteamLibrary 也叫 library，但里面是游戏。
                    // 快速看一眼有没有音频内容/库描述文件，把纯名字命中的假阳性挡掉。
                    if (LooksLikeAudioContent(directory))
                    {
                        candidates.Add(directory);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 某个盘读不了就跳过，不影响其它盘
            }
        }

        return candidates;
    }

    /// <summary>
    /// 候选目录的廉价内容校验：两层内有没有成规模的音频文件或库描述文件。
    /// 只看 300 个条目就够判断——音源库一定在顶层或第二层就露出音频，
    /// 而 SteamLibrary 这类容器前几百个条目里几乎不会有 .wav。
    /// </summary>
    internal static bool LooksLikeAudioContent(string directory)
    {
        string[] audioExtensions = [".wav", ".ncw", ".aif", ".aiff", ".flac", ".mp3", ".ogg"];
        string[] descriptors = ["*.nicnt", "*.nkl", "*.nkc", "*.vslibrary", "*.h2p"];

        var audioHits = 0;
        var inspected = 0;

        try
        {
            foreach (var descriptor in descriptors)
            {
                if (Directory.EnumerateFiles(directory, descriptor, SearchOption.TopDirectoryOnly).Any())
                {
                    return true;
                }
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if (++inspected > 300)
                {
                    break;
                }

                if (audioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    if (++audioHits >= 5)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        return false;
    }

    public Task<IReadOnlyList<LibraryRoot>> ListLibraryRootsAsync(CancellationToken ct = default) =>
        _database.ReadAsync(conn => _roots.ListAsync(conn), ct);

    /// <summary>
    /// 添加音源库根目录。立即验证目录可访问——加错了马上知道，而不是等下一次全量扫描。
    /// </summary>
    public async Task<LibraryRoot> AddLibraryRootAsync(string path, string? label = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw PlatformException.Param("path required");
        }

        var normalized = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
        if (!Directory.Exists(normalized))
        {
            throw new PlatformException(ErrorCodes.LibraryRootUnavailable,
                $"Library root '{normalized}' does not exist or is not accessible.");
        }

        var root = new LibraryRoot
        {
            Path = normalized,
            Label = label,
            Source = "user",
            AddedAt = DateTimeOffset.UtcNow,
            IsAvailable = true,
        };

        await _database.WriteAsync(ctx => _roots.UpsertAsync(ctx, root), ct);
        return root;
    }

    public async Task<bool> RemoveLibraryRootAsync(string path, CancellationToken ct = default)
    {
        var normalized = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
        return await _database.WriteAsync(ctx => _roots.RemoveAsync(ctx, normalized), ct);
    }

    // ---------------- 扫描历史 ----------------

    public async Task<IReadOnlyList<ScanRunInfo>> GetScanHistoryAsync(
        int limit = 10, string? runId = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(runId))
        {
            var changes = await _database.ReadAsync(conn => _changes.ForRunAsync(conn, runId), ct);
            var runs = await _database.ReadAsync(conn => _changes.RecentRunsAsync(conn, 100), ct);
            var match = runs.FirstOrDefault(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
            return match is null ? [] : [match with { Changes = changes }];
        }

        return await _database.ReadAsync(conn => _changes.RecentRunsAsync(conn, limit), ct);
    }

    // ---------------- 插件探测上报 ----------------

    /// <summary>
    /// 接收外部产品（目前是 Audio Bus）上报的插件探测结果，并据此提升能力等级。
    ///
    /// 这是"插件能不能加载"的唯一正当来源：
    /// Platform 若在自己进程里 LoadLibrary + GetPluginFactory，一个坏插件就能把 Host 带走，
    /// 而 Audio Bus 已经有隔离子进程。谁有能力安全测，谁来测，Platform 只记账。
    /// </summary>
    public async Task<PluginProbeApplyResult> ApplyPluginProbeAsync(
        PluginProbeReport report, CancellationToken ct = default)
    {
        var tool = await FindToolForProbeAsync(report, ct);

        await _database.WriteAsync(ctx => _probes.AppendAsync(ctx, report, tool?.ToolId), ct);

        if (tool is null)
        {
            return new PluginProbeApplyResult
            {
                Matched = false,
                Note = "说明书中没有匹配的插件（既没匹配到 toolId，也没匹配到 Cid）。请先扫描或确认插件已登记。",
            };
        }

        if (tool.Kind is not (ToolKind.Vst3Plugin or ToolKind.Vst2Plugin))
        {
            return new PluginProbeApplyResult
            {
                Matched = true,
                ToolId = tool.ToolId,
                PreviousLevel = tool.Level,
                Level = tool.Level,
                Note = $"该条目类型为 {tool.Kind}，不接受插件探测结果。",
            };
        }

        var (updated, raised) = Elevate(tool, report);

        await _database.WriteAsync(async ctx =>
        {
            await _store.UpsertAsync(ctx, updated);
            await _store.AppendVerificationAsync(ctx, updated.ToolId, updated.Level,
                $"宿主上报（{report.ReportedBy}）：{DescribeProbe(report)}",
                new JsonObject
                {
                    ["reportedBy"] = report.ReportedBy,
                    ["load"] = report.Load.ToString(),
                    ["parametersReadable"] = report.ParametersReadable,
                    ["parametersWritable"] = report.ParametersWritable,
                    ["audioProcessed"] = report.AudioProcessed,
                    ["automationVerified"] = report.AutomationVerified,
                });
        }, ct);

        return new PluginProbeApplyResult
        {
            Matched = true,
            ToolId = updated.ToolId,
            PreviousLevel = tool.Level,
            Level = updated.Level,
            RaisedCapabilities = raised,
            Note = DescribeProbe(report),
        };
    }

    private async Task<ToolRecord?> FindToolForProbeAsync(PluginProbeReport report, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(report.ToolId))
        {
            var byId = await GetAsync(report.ToolId, ct);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (string.IsNullOrWhiteSpace(report.Cid))
        {
            return null;
        }

        var normalized = NormalizeCid(report.Cid);

        var candidates = await ListAsync(new ToolQuery
        {
            Kinds = [ToolKind.Vst3Plugin, ToolKind.Vst2Plugin],
            Limit = 5000,
        }, ct);

        return candidates.FirstOrDefault(t =>
            t.Evidence?["cid"]?.GetValue<string>() is { } cid && NormalizeCid(cid) == normalized);
    }

    private static string NormalizeCid(string cid) =>
        cid.Replace("{", string.Empty).Replace("}", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

    /// <summary>
    /// 按上报结果提升能力等级。规则：**只按实测到的那一级提升，不多抬一格**。
    /// 加载成功但没测参数 → 只把 host-load 提到 Invocable，process-audio 原样不动。
    /// </summary>
    private static (ToolRecord Updated, IReadOnlyList<string> Raised) Elevate(ToolRecord tool, PluginProbeReport report)
    {
        var raised = new List<string>();
        var capabilities = new List<ToolCapability>();

        foreach (var capability in tool.Capabilities)
        {
            var updated = capability;

            switch (capability.CapabilityId)
            {
                case "host-load":
                    if (report.Load == PluginLoadOutcome.Loaded && capability.Level < VerificationLevel.Invocable)
                    {
                        updated = capability with
                        {
                            Level = VerificationLevel.Invocable,
                            Stability = AutomationStability.Stable,
                            Limitation = null,
                            DoesNotSupport = [],
                        };
                        raised.Add(capability.CapabilityId);
                    }
                    else if (report.Load is PluginLoadOutcome.Failed or PluginLoadOutcome.CrashedHost)
                    {
                        // 失败也是结论：写进限制，免得下游反复试。
                        updated = capability with
                        {
                            Level = VerificationLevel.Verified,
                            Stability = AutomationStability.Absent,
                            DoesNotSupport = [$"在 {report.ReportedBy} 中加载失败"],
                            Limitation = report.Load == PluginLoadOutcome.CrashedHost
                                ? "加载时导致宿主崩溃（已由隔离子进程兜住）；不要在同一进程内重试。"
                                : $"宿主加载失败：{report.Notes ?? "无详情"}",
                        };
                        raised.Add(capability.CapabilityId);
                    }

                    break;

                case "parameters":
                    if (report.ParametersReadable == true && capability.Level < VerificationLevel.Invocable)
                    {
                        updated = capability with
                        {
                            Level = VerificationLevel.Invocable,
                            Stability = AutomationStability.Stable,
                            Supports = capability.Supports.Concat(["枚举参数", "读取当前参数值"]).Distinct().ToList(),
                            Limitation = report.ParametersWritable == true
                                ? null
                                : "参数可读，但宿主未确认可写回。",
                        };
                        raised.Add(capability.CapabilityId);
                    }

                    break;

                case "process-audio":
                    if (report.AudioProcessed == true && capability.Level < VerificationLevel.Invocable)
                    {
                        updated = capability with
                        {
                            Level = VerificationLevel.Invocable,
                            Stability = AutomationStability.Stable,
                            Limitation = null,
                        };
                        raised.Add(capability.CapabilityId);
                    }

                    break;
            }

            capabilities.Add(updated);
        }

        // 自动化验证：只有明确报"能参数化驱动并确认结果"才给 Controllable。
        if (report.AutomationVerified == true)
        {
            capabilities = capabilities
                .Select(c => c.CapabilityId is "parameters" or "process-audio" && c.Level >= VerificationLevel.Invocable
                    ? c with { Level = VerificationLevel.Controllable, Stability = AutomationStability.Stable }
                    : c)
                .ToList();

            if (!raised.Contains("automation"))
            {
                raised.Add("automation");
            }
        }

        var level = capabilities.Count == 0 ? tool.Level : capabilities.Max(c => c.Level);

        return (tool with
        {
            Capabilities = capabilities,
            Level = level,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            LastVerificationNote = $"宿主 {report.ReportedBy} 上报：{DescribeProbe(report)}",
            // 有真实宿主结论后，"加载级验证未实现"这条就不再适用。
            Limitations = tool.Limitations.Where(l => !l.Contains("加载")).ToList(),
        }, raised);
    }

    private static string DescribeProbe(PluginProbeReport report)
    {
        var parts = new List<string> { $"加载={report.Load}" };
        if (report.ParametersReadable is { } pr)
        {
            parts.Add($"参数可读={pr}");
        }

        if (report.ParametersWritable is { } pw)
        {
            parts.Add($"参数可写={pw}");
        }

        if (report.AudioProcessed is { } audio)
        {
            parts.Add($"音频处理={audio}");
        }

        if (report.AutomationVerified is { } auto)
        {
            parts.Add($"自动化={auto}");
        }

        return string.Join("，", parts) +
               (string.IsNullOrWhiteSpace(report.Notes) ? string.Empty : $"；备注：{report.Notes}");
    }
}
