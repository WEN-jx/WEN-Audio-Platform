using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using System.IO.Pipes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace WEN.Audio.Security;

/// <summary>已注册应用的连接会话（令牌 → 身份/能力）。</summary>
public sealed class ApplicationSession
{
    public required string Token { get; init; }
    public required string ApplicationId { get; init; }
    public required ApplicationKind Kind { get; init; }
    public required IReadOnlyList<Capability> Capabilities { get; init; }

    /// <summary>v1.1 可扩展能力声明。</summary>
    public IReadOnlyList<CapabilityDeclaration> CapabilityDeclarations { get; init; } = [];

    /// <summary>v1.1 应用声明域。</summary>
    public IReadOnlyList<DomainDeclaration> Domains { get; init; } = [];

    public string? ProtocolVersion { get; init; }

    public DateTimeOffset RegisteredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 应用注册表：令牌签发/校验 + 能力持久化。
/// 令牌为进程生命周期内随机值；Host 重启后失效，客户端需重新注册。
/// </summary>
public sealed class ApplicationRegistry
{
    private readonly ConcurrentDictionary<string, ApplicationSession> _sessions = new();
    private readonly ApplicationStore _store = new();
    private readonly PlatformDatabase _database;

    public ApplicationRegistry(PlatformDatabase database)
    {
        _database = database;
    }

    public async Task<ApplicationSession> RegisterAsync(
        ApplicationRegistration registration, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(registration.ApplicationId))
        {
            throw PlatformException.Param("applicationId is required.");
        }

        var session = new ApplicationSession
        {
            Token = GenerateToken(),
            ApplicationId = registration.ApplicationId,
            Kind = registration.Kind,
            Capabilities = registration.Capabilities,
            CapabilityDeclarations = registration.CapabilityDeclarations,
            Domains = registration.Domains,
            ProtocolVersion = registration.ProtocolVersion,
        };

        _sessions[session.Token] = session;

        await _database.WriteAsync(async ctx =>
        {
            await _store.UpsertRegistrationAsync(ctx, registration);
        }, ct);

        return session;
    }

    public ApplicationSession? GetSession(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        return _sessions.TryGetValue(token, out var session) ? session : null;
    }

    public ApplicationSession RequireSession(string? token)
    {
        var session = GetSession(token);
        if (session is null)
        {
            throw new PlatformException(ErrorCodes.TokenInvalid, "Missing or invalid token. Call RegisterApplication first.");
        }

        return session;
    }

    /// <summary>连接关闭时回收会话。令牌不可复用，回收后旧令牌立即失效。</summary>
    public void Unregister(string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            _sessions.TryRemove(token, out _);
        }
    }

    public IReadOnlyList<ApplicationSession> ActiveSessions =>
        _sessions.Values.OrderBy(s => s.RegisteredAt).ToList();

    public int ActiveCount => _sessions.Count;

    private static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

/// <summary>方法 → 能力 授权表（第八部分/第九部分）。</summary>
public static class AuthorizationService
{
    private static readonly Dictionary<string, Capability[]> Requirements = new(StringComparer.Ordinal)
    {
        [Methods.CreateAsset] = [Capability.AssetManagement],
        [Methods.UpdateMetadata] = [Capability.AssetManagement, Capability.Tag],
        [Methods.CreateAssetVersion] = [Capability.AssetManagement],
        [Methods.PublishAsset] = [Capability.AssetManagement, Capability.Publish],
        [Methods.UpdateAssetLocation] = [Capability.Rename, Capability.Organize, Capability.Move, Capability.AssetManagement],
        [Methods.SearchAssets] = [Capability.Search, Capability.AssetManagement],
        [Methods.CreateTask] = [Capability.Organize, Capability.AssetManagement],
        [Methods.ReportOperation] = [Capability.Organize, Capability.AssetManagement, Capability.Scan, Capability.Hash, Capability.Move, Capability.Rename, Capability.Restore],

        // v1.2 公共文件身份（ADR-012）
        [Methods.BindAssetFile] = [Capability.AssetManagement, Capability.Organize, Capability.Scan],
        [Methods.MoveAssetFile] = [Capability.Rename, Capability.Move, Capability.Organize, Capability.AssetManagement],
        [Methods.SetAssetFileState] = [Capability.AssetManagement, Capability.Organize, Capability.Scan],
        [Methods.ListAssetFiles] = [Capability.Search, Capability.Resolve, Capability.AssetManagement, Capability.Scan, Capability.Organize],
        [Methods.GetAssetFileByPath] = [Capability.Search, Capability.Resolve, Capability.AssetManagement, Capability.Scan, Capability.Organize],
    };

    /// <summary>
    /// v1.1 可扩展能力声明授权表。与 v1.0 枚举表按“或”合并：
    /// 新域应用无需为了创建任务/发布事件而声明旧资产能力。
    /// </summary>
    private static readonly Dictionary<string, string[]> DeclarationRequirements = new(StringComparer.Ordinal)
    {
        [Methods.CreateTask] = [CapabilityNames.TaskInitiator],
        [Methods.PublishDomainEvent] = [CapabilityNames.PublishEvent],

        // v1.3 能力说明书：读、发现、验证按风险拆成三档权限。
        // 读说明书是常规操作；触发全盘扫描与验证会摸磁盘、可能启动进程，
        // 必须由应用显式声明后才允许，不能因为"注册了"就默认能做。
        [Methods.ListTools] = [CapabilityNames.CapabilityRead],
        [Methods.GetTool] = [CapabilityNames.CapabilityRead],
        [Methods.GetToolCatalog] = [CapabilityNames.CapabilityRead],
        [Methods.DiscoverTools] = [CapabilityNames.CapabilityDiscover],
        [Methods.VerifyTools] = [CapabilityNames.CapabilityVerify],

        // v1.4
        [Methods.GetScanHistory] = [CapabilityNames.CapabilityRead],
        [Methods.ListLibraryRoots] = [CapabilityNames.CapabilityRead],
        [Methods.AddLibraryRoot] = [CapabilityNames.CapabilityConfigure],
        [Methods.RemoveLibraryRoot] = [CapabilityNames.CapabilityConfigure],
        // 探测结果只接受已声明 verify 的应用上报（目前是 Audio Bus）。
        [Methods.ReportPluginProbe] = [CapabilityNames.CapabilityVerify],
    };

    /// <summary>无需令牌的方法（注册/握手/健康检查）。</summary>
    public static bool IsAnonymous(string method) => method is
        Methods.Ping or Methods.RegisterApplication or Methods.GetPlatformInfo or Methods.CheckCompatibility;

    /// <summary>有授权要求的方法集合（诊断与一致性测试用）。</summary>
    public static IReadOnlyCollection<string> MethodsWithRequirements =>
        Requirements.Keys.Concat(DeclarationRequirements.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static void Authorize(ApplicationSession session, string method)
    {
        var hasLegacy = Requirements.TryGetValue(method, out var allowed);
        var hasDeclaration = DeclarationRequirements.TryGetValue(method, out var requiredDeclarations);
        if (!hasLegacy && !hasDeclaration)
        {
            return;
        }

        var legacyAllowed = hasLegacy && allowed!.Any(c => session.Capabilities.Contains(c));
        var declarationAllowed = hasDeclaration && requiredDeclarations!.Any(required =>
            session.CapabilityDeclarations.Any(d =>
                string.Equals(d.Name, required, StringComparison.Ordinal)));

        if (legacyAllowed || declarationAllowed)
        {
            return;
        }

        var requiredNames = new List<string>();
        if (hasLegacy)
        {
            requiredNames.AddRange(allowed!.Select(c => c.ToString()));
        }

        if (hasDeclaration)
        {
            requiredNames.AddRange(requiredDeclarations!);
        }

        throw new PlatformException(ErrorCodes.CapabilityDenied,
            $"Application '{session.ApplicationId}' lacks capability for method '{method}'. Requires one of: {string.Join(", ", requiredNames)}.");
    }
}

/// <summary>命名管道安全配置：DACL 仅授权当前用户 SID（内核层拒绝未授权进程）。</summary>
public static class PipeSecurityConfig
{
    /// <summary>
    /// 尽力而为设置管道 DACL（仅 Allow 当前用户）。
    /// 不设审计规则：PipeAuditRule 需要 SeSecurityPrivilege（管理员权限），普通用户进程会
    /// UnauthorizedAccessException。
    /// SetAccessControl 本身在受限令牌环境（沙箱/某些企业策略）也会 UnauthorizedAccessException——
    /// 此时**必须放过**：NamedPipeServerStream 构造时已按进程默认 DACL 创建管道
    /// （默认 DACL 即只允许当前用户），安全姿态不降级；若因 ACL 失败而中断管道创建，
    /// 管道对象已存在于内核但无人监听，客户端会连接后永久挂起（远糟于无显式 ACL）。
    /// </summary>
    /// <returns>true=已应用显式 DACL；false=沿用默认 DACL（已记警告）。</returns>
    public static bool Apply(NamedPipeServerStream pipe, Action<string>? log = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var currentUser = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("Cannot resolve current user SID for pipe ACL.");

            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                AccessControlType.Allow));
            pipe.SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        {
            log?.Invoke($"[PipeSecurity] explicit DACL skipped ({ex.GetType().Name}); " +
                        "pipe uses process default DACL (current user only).");
            return false;
        }
    }
}
