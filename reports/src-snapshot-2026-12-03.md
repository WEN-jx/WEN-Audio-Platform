# 源码快照包 — 2026-12-03（供下一位开发者）

> 本文件由脚本从磁盘原样导出，**未做任何删改**。每份文件带行数与 sha256 前 12 位，可用于核对是否被改动。
> 快照对应的提交：Platform `cb4ec0b`（1.4）、Audio Bus `eaedb8c`（v3）。两仓库当时工作区均干净。
> **以各仓库磁盘上的文件为准**；本包只是便于一次性阅读。

## 目录

| # | 文件 | 行数 | sha256 |
|---:|---|---:|---|
| 1 | `src/WEN.Audio.Contracts/JsonRpcModel.cs` | 324 | `e062204afc99` |
| 2 | `src/WEN.Audio.Protocol/PlatformServices.cs` | 885 | `91bd24aebfb9` |
| 3 | `src/WEN.Audio.Protocol/ProtocolHandler.cs` | 491 | `636ca46b25fe` |
| 4 | `src/WEN.Audio.Security/Security.cs` | 250 | `6b3ad5d331ed` |
| 5 | `src/WEN.Audio.SDK/PlatformClient.cs` | 495 | `52dc950dc0bc` |
| 6 | `tests/Integration/SessionLifecycleTests.cs` | 119 | `abd1f419987d` |
| 7 | `tests/Integration/MethodRegistryTests.cs` | 145 | `898c15ad33f8` |
| 8 | `docs/Spec/api-reference.md` | 198 | `9a2cdf38703d` |
| 9 | `src/WenAudioBus/Integration/PlatformContract.cs` | 273 | `56f59b0a479c` |
| 10 | `src/WenAudioBus/Integration/PlatformAdapter.cs` | 355 | `ffbf4f1968c7` |
| 11 | `src/WenAudioBus/Integration/PlatformConnection.cs` | 379 | `cfc3fb34f30c` |
| 12 | `src/WenAudioBus/Core/Plugins/Bridge/PluginBridgeProtocol.cs` | 378 | `6eda54b3d5a9` |
| 13 | `src/WenAudioBus/Core/Plugins/IsolatedPluginScanner.cs` | 422 | `02cb3ffd6b7f` |
| 14 | `src/WenAudioBus/Core/Plugins/PluginCreateProbe.cs` | 407 | `adccbe108ced` |
| 15 | `src/WEN.Audio.Contracts/ToolModel.cs` | 637 | `819cf4186d3a` |

---

# A. Platform 主仓库（闭环 1 用）


## 1. `src/WEN.Audio.Contracts/JsonRpcModel.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：324 ／ sha256(前12)：`e062204afc99`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WEN.Audio.Contracts;

/// <summary>JSON-RPC 2.0 请求。Id 为 string 或 long。</summary>
public sealed record JsonRpcRequest
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    [JsonPropertyName("method")]
    public required string Method { get; init; }

    [JsonPropertyName("params")]
    public JsonObject? Params { get; init; }

    /// <summary>string 或 long；通知（无 Id）为 null。</summary>
    [JsonPropertyName("id")]
    public object? Id { get; init; }
}

/// <summary>JSON-RPC 2.0 响应（成功或错误二选一）。result 可为任意 JSON 值（对象/数组/标量）。</summary>
public sealed record JsonRpcResponse
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    [JsonPropertyName("id")]
    public object? Id { get; init; }

    [JsonPropertyName("result")]
    public JsonNode? Result { get; init; }

    [JsonPropertyName("error")]
    public JsonRpcErrorBody? Error { get; init; }

    public static JsonRpcResponse Success(object? id, JsonNode result) =>
        new() { Id = id, Result = result };

    public static JsonRpcResponse Fail(object? id, int code, string message, JsonObject? data = null) =>
        new() { Id = id, Error = new JsonRpcErrorBody { Code = code, Message = message, Data = data } };
}

public sealed record JsonRpcErrorBody
{
    [JsonPropertyName("code")]
    public required int Code { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("data")]
    public JsonObject? Data { get; init; }
}

/// <summary>JSON-RPC 2.0 通知（Host 推送事件用）。</summary>
public sealed record JsonRpcNotification
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    [JsonPropertyName("method")]
    public required string Method { get; init; }

    [JsonPropertyName("params")]
    public required JsonObject Params { get; init; }
}

/// <summary>公共方法名（协议冻结，ADR-008/010）。</summary>
public static class Methods
{
    public const string Ping = "Ping";
    public const string RegisterApplication = "RegisterApplication";
    public const string GetPlatformInfo = "GetPlatformInfo";
    public const string CheckCompatibility = "CheckCompatibility";
    public const string GetApplicationCapabilities = "GetApplicationCapabilities";
    public const string ListApplications = "ListApplications";

    // v1.1 通用域接口
    public const string PublishDomainEvent = "PublishDomainEvent";

    public const string GetAsset = "GetAsset";
    public const string ResolveAsset = "ResolveAsset";
    public const string SearchAssets = "SearchAssets";
    public const string GetAssetLocation = "GetAssetLocation";
    public const string GetAssetRelationships = "GetAssetRelationships";
    public const string CreateAsset = "CreateAsset";
    public const string UpdateMetadata = "UpdateMetadata";
    public const string CreateAssetVersion = "CreateAssetVersion";
    public const string PublishAsset = "PublishAsset";

    public const string SubscribeEvents = "SubscribeEvents";
    public const string AcknowledgeEvent = "AcknowledgeEvent";

    public const string CreateTask = "CreateTask";
    public const string AcceptTask = "AcceptTask";
    public const string UpdateTaskStatus = "UpdateTaskStatus";
    public const string FailTask = "FailTask";
    public const string CompleteTask = "CompleteTask";
    public const string GetTaskResult = "GetTaskResult";
    public const string ListPendingTasks = "ListPendingTasks";
    public const string CancelTask = "CancelTask";

    public const string ReportOperation = "ReportOperation";
    public const string UpdateAssetLocation = "UpdateAssetLocation";

    // v1.2 公共文件身份（ADR-012）：Asset ↔ File ↔ Location 三方映射
    public const string BindAssetFile = "BindAssetFile";
    public const string MoveAssetFile = "MoveAssetFile";
    public const string ListAssetFiles = "ListAssetFiles";
    public const string GetAssetFileByPath = "GetAssetFileByPath";

    // v1.2 事件投递诊断（无法送达的事件记录，用于对账）
    public const string GetDeliveryFailures = "GetDeliveryFailures";

    // v1.3 本机能力说明书（ADR-015）：发现 → 登记 → 验证 → 对外读取
    public const string DiscoverTools = "DiscoverTools";
    public const string ListTools = "ListTools";
    public const string GetTool = "GetTool";
    public const string VerifyTools = "VerifyTools";
    public const string GetToolCatalog = "GetToolCatalog";

    // v1.4 扫描历史 / 音源库根目录 / 插件探测上报
    public const string GetScanHistory = "GetScanHistory";
    public const string ListLibraryRoots = "ListLibraryRoots";
    public const string AddLibraryRoot = "AddLibraryRoot";
    public const string RemoveLibraryRoot = "RemoveLibraryRoot";
    public const string ReportPluginProbe = "ReportPluginProbe";
}

/// <summary>推送用通知方法名。</summary>
public static class NotificationMethods
{
    public const string PlatformEvent = "PlatformEvent";
}

/// <summary>
/// 平台错误码。JSON-RPC 标准码 + 平台自定义区间 -32001..-32099。
/// 完整清单见 docs/Standards/error-codes.md。
/// </summary>
public static class ErrorCodes
{
    // JSON-RPC 标准
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    // 安全
    public const int Unauthorized = -32001;
    public const int TokenInvalid = -32002;
    public const int CapabilityDenied = -32003;
    public const int DestructiveOperationNotConfirmed = -32004;

    // 资产
    public const int AssetNotFound = -32010;
    public const int AssetLocationMissing = -32011;
    public const int AssetStateConflict = -32012;
    public const int ContentHashMismatch = -32013;
    public const int AssetAlreadyExists = -32014;
    public const int PendingVerification = -32015;

    // 任务
    public const int TaskNotFound = -32020;
    public const int TaskStateIllegal = -32021;
    public const int TaskNotTargetedAtYou = -32022;
    public const int TaskIdempotencyConflict = -32023;

    /// <summary>调用方既不是任务的发起方也不是执行方：无权读取或改变该任务（ADR-014）。</summary>
    public const int TaskNotAuthorized = -32024;

    // 操作
    public const int OperationNotFound = -32030;
    public const int ApplicationNotRegistered = -32031;
    public const int DuplicateIdempotencyKey = -32032;

    // 版本/迁移
    public const int VersionIncompatible = -32040;
    public const int MigrationInProgress = -32041;
    public const int StorageUnavailable = -32042;

    // 限流
    public const int RateLimited = -32050;

    // 通用域事件/任务（v1.1）
    public const int EventLoopDetected = -32060;

    // 公共文件身份（v1.2 / ADR-012）
    public const int AssetFileNotFound = -32070;
    public const int AssetFilePathConflict = -32071;

    // 本机能力说明书（v1.3 / ADR-015）
    public const int ToolNotFound = -32080;
    public const int DiscoveryFailed = -32081;
    public const int ToolVerificationUnsupported = -32082;

    // 音源库 / 插件探测（v1.4）
    public const int LibraryRootNotFound = -32083;
    public const int LibraryRootUnavailable = -32084;
    public const int PluginProbeRejected = -32085;

    public static string NameOf(int code) => code switch
    {
        ParseError => "PARSE_ERROR",
        InvalidRequest => "INVALID_REQUEST",
        MethodNotFound => "METHOD_NOT_FOUND",
        InvalidParams => "INVALID_PARAMS",
        InternalError => "INTERNAL_ERROR",
        Unauthorized => "UNAUTHORIZED",
        TokenInvalid => "TOKEN_INVALID",
        CapabilityDenied => "CAPABILITY_DENIED",
        DestructiveOperationNotConfirmed => "DESTRUCTIVE_OPERATION_NOT_CONFIRMED",
        AssetNotFound => "ASSET_NOT_FOUND",
        AssetLocationMissing => "ASSET_LOCATION_MISSING",
        AssetStateConflict => "ASSET_STATE_CONFLICT",
        ContentHashMismatch => "CONTENT_HASH_MISMATCH",
        AssetAlreadyExists => "ASSET_ALREADY_EXISTS",
        PendingVerification => "PENDING_VERIFICATION",
        TaskNotFound => "TASK_NOT_FOUND",
        TaskStateIllegal => "TASK_STATE_ILLEGAL",
        TaskNotTargetedAtYou => "TASK_NOT_TARGETED_AT_YOU",
        TaskIdempotencyConflict => "TASK_IDEMPOTENCY_CONFLICT",
        TaskNotAuthorized => "TASK_NOT_AUTHORIZED",
        OperationNotFound => "OPERATION_NOT_FOUND",
        ApplicationNotRegistered => "APPLICATION_NOT_REGISTERED",
        DuplicateIdempotencyKey => "DUPLICATE_IDEMPOTENCY_KEY",
        VersionIncompatible => "VERSION_INCOMPATIBLE",
        MigrationInProgress => "MIGRATION_IN_PROGRESS",
        StorageUnavailable => "STORAGE_UNAVAILABLE",
        RateLimited => "RATE_LIMITED",
        EventLoopDetected => "EVENT_LOOP_DETECTED",
        AssetFileNotFound => "ASSET_FILE_NOT_FOUND",
        AssetFilePathConflict => "ASSET_FILE_PATH_CONFLICT",
        ToolNotFound => "TOOL_NOT_FOUND",
        DiscoveryFailed => "DISCOVERY_FAILED",
        ToolVerificationUnsupported => "TOOL_VERIFICATION_UNSUPPORTED",
        LibraryRootNotFound => "LIBRARY_ROOT_NOT_FOUND",
        LibraryRootUnavailable => "LIBRARY_ROOT_UNAVAILABLE",
        PluginProbeRejected => "PLUGIN_PROBE_REJECTED",
        _ => "UNKNOWN",
    };
}

/// <summary>Host 内部异常：携带平台错误码，Protocol 层统一映射为 JSON-RPC 错误。</summary>
public sealed class PlatformException : Exception
{
    public int Code { get; }

    public JsonObject? ErrorData { get; }

    public PlatformException(int code, string message, JsonObject? data = null)
        : base(message)
    {
        Code = code;
        ErrorData = data;
    }

    public static PlatformException Param(string message) =>
        new(ErrorCodes.InvalidParams, message);

    public static PlatformException AssetNotFound(AssetId id) =>
        new(ErrorCodes.AssetNotFound, $"Asset '{id}' not found.");

    public static PlatformException TaskNotFound(string id) =>
        new(ErrorCodes.TaskNotFound, $"Task '{id}' not found.");

    public static PlatformException TaskStateIllegal(string taskId, TaskStatus from, TaskStatus to) =>
        new(ErrorCodes.TaskStateIllegal,
            $"Illegal task transition for '{taskId}': {from} -> {to}.");

    /// <summary>调用方不是该任务的参与方（既非发起方也非执行方）。</summary>
    public static PlatformException TaskNotAuthorized(string taskId, string applicationId, string source, string target) =>
        new(ErrorCodes.TaskNotAuthorized,
            $"Application '{applicationId}' is neither the source ('{source}') nor the target ('{target}') of task '{taskId}'.");

    public static PlatformException AssetFileNotFound(FileId id) =>
        new(ErrorCodes.AssetFileNotFound, $"Asset file '{id}' not found.");

    public static PlatformException ToolNotFound(string toolId) =>
        new(ErrorCodes.ToolNotFound, $"Tool '{toolId}' not found in the capability catalog.");

    public static PlatformException AssetFilePathConflict(string path, AssetId boundTo, AssetId requested) =>
        new(ErrorCodes.AssetFilePathConflict,
            $"Path '{path}' is already bound to asset '{boundTo}'; refusing to silently rebind to '{requested}'.");
}

/// <summary>公共 JSON 序列化选项（协议冻结：camelCase，枚举为字符串，时间 ISO-8601）。</summary>
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(),
            new AssetIdConverter(),
            new ContentIdConverter(),
            new StringIdConverterFactory(),
        },
    };

    public static readonly JsonSerializerOptions Indented = new(JsonDefaults.Wire)
    {
        WriteIndented = true,
    };

    /// <summary>
    /// 把任意 DTO 转成线格式 <see cref="JsonObject"/>，用于装配 RPC 参数与事件载荷。
    /// 始终返回新实例（不与他人共享节点），调用方可安全地往结果里补字段。
    /// </summary>
    public static JsonObject? ToObject(object? value) => value switch
    {
        null => null,
        JsonObject obj => (JsonObject)obj.DeepClone(),
        JsonNode node => node.DeepClone() as JsonObject,
        string s => JsonNode.Parse(s) as JsonObject,
        _ => JsonSerializer.SerializeToNode(value, Wire) as JsonObject,
    };
}
```


## 2. `src/WEN.Audio.Protocol/PlatformServices.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：885 ／ sha256(前12)：`91bd24aebfb9`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Discovery;
using WEN.Audio.Events;
using WEN.Audio.Security;
using WEN.Audio.Storage;

namespace WEN.Audio.Protocol;

/// <summary>
/// 协议服务层：资产/任务/平台 API 的 Host 侧实现。
/// 所有变更遵循同一事务模式：投影 + 事件同事务提交，提交后派发。
/// </summary>
public sealed class PlatformServices
{
    private readonly PlatformDatabase _database;
    private readonly ApplicationRegistry _registry;
    private readonly EventDispatcher _dispatcher;
    private readonly LoopGuard _loopGuard = new();
    private readonly AssetStore _assets = new();
    private readonly TaskStore _tasks = new();
    private readonly EventStore _events = new();
    private readonly ApplicationStore _applications = new();
    private readonly OperationStore _operations = new();
    private readonly AssetFileStore _files = new();

    public PlatformServices(PlatformDatabase database, ApplicationRegistry registry, EventDispatcher dispatcher)
    {
        _database = database;
        _registry = registry;
        _dispatcher = dispatcher;
        Capabilities = new CapabilityCatalog(database);
    }

    /// <summary>
    /// 本机能力说明书（v1.3）。它是"发现/登记/验证"的权威入口，
    /// 但**不转发工具调用**：其它模块读完说明书自己去调，Platform 不做中间人。
    /// </summary>
    public CapabilityCatalog Capabilities { get; }

    public string HostVersion { get; set; } = ProtocolVersions.Host;
    public string ProtocolVersion { get; set; } = ProtocolVersions.Current;
    public string MinClientProtocolVersion { get; set; } = ProtocolVersions.MinClient;
    public string ContractVersion { get; set; } = ProtocolVersions.Contract;

    // ---------------- 平台 ----------------

    public PlatformInfo GetPlatformInfo() => new()
    {
        ProtocolVersion = ProtocolVersion,
        ContractVersion = ContractVersion,
        HostVersion = HostVersion,
        MinClientProtocolVersion = MinClientProtocolVersion,
        ServerTime = DateTimeOffset.UtcNow,
        ConnectedApplications = _registry.ActiveCount,
        SupportedMethods = AllMethods(),
        ProtocolFeatures = WEN.Audio.Contracts.ProtocolFeatures.All,
        DataDirectory = _database.Options.DataDirectory,
    };

    public CompatibilityResult CheckCompatibility(string clientProtocolVersion)
    {
        var client = Version.Parse(clientProtocolVersion);
        var minClient = Version.Parse(MinClientProtocolVersion);
        var compatible = client.Major == minClient.Major && client >= minClient;
        return new CompatibilityResult
        {
            Compatible = compatible,
            Reason = compatible ? null : $"Client protocol {clientProtocolVersion} incompatible with host [{MinClientProtocolVersion}..{ProtocolVersion}].",
            ProtocolVersion = ProtocolVersion,
            MinClientProtocolVersion = MinClientProtocolVersion,
        };
    }

    public async Task<IReadOnlyList<ApplicationCapabilities>> GetApplicationCapabilitiesAsync() =>
        await _database.ReadAsync(conn => _applications.ListAsync(conn));

    /// <summary>v1.1 应用发现：返回应用身份、域、能力声明与协议版本。</summary>
    public async Task<IReadOnlyList<ApplicationCapabilities>> ListApplicationsAsync() =>
        await _database.ReadAsync(conn => _applications.ListAsync(conn));

    /// <summary>
    /// v1.1 通用领域事件发布。事件以 Domain + EventName + Subject 描述业务语义，
    /// 不要求 AssetId；同一幂等键重复发布返回既有事件。
    /// </summary>
    public async Task<EventEnvelope> PublishDomainEventAsync(
        string applicationId, DomainEventPublishRequest request, CancellationToken ct = default)
    {
        ValidateDomainEvent(request);

        var eventIdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : request.IdempotencyKey.Trim();

        var (stored, appended) = await _database.WriteAsync(async ctx =>
        {
            if (eventIdempotencyKey is not null)
            {
                var existing = await _events.GetByIdempotencyKeyAsync(
                    ctx.Connection, applicationId, eventIdempotencyKey, ctx.Transaction);
                if (existing is not null)
                {
                    return (existing, false);
                }
            }

            var envelope = EventFactory.Create(
                EventType.DomainEvent,
                applicationId,
                request.Payload,
                correlationId: request.CorrelationId,
                causationId: request.CausationId,
                taskId: request.TaskId,
                idempotencyKey: eventIdempotencyKey,
                domain: request.Domain,
                eventName: request.EventName,
                subject: request.Subject,
                objects: request.Objects,
                schemaVersion: SchemaVersions.DomainEvent);

            if (!_loopGuard.Allow(envelope))
            {
                throw new PlatformException(ErrorCodes.EventLoopDetected,
                    $"Domain event '{request.EventName}' rejected by loop guard.");
            }

            return (await _events.AppendAsync(ctx, envelope), true);
        }, ct);

        // 幂等重放返回既有事件，但不重复推送；首次入库才派发。
        if (appended)
        {
            await _dispatcher.PublishAsync(stored);
        }

        return stored;
    }

    private static void ValidateDomainEvent(DomainEventPublishRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Domain))
        {
            throw PlatformException.Param("domain is required.");
        }

        if (string.IsNullOrWhiteSpace(request.EventName))
        {
            throw PlatformException.Param("eventName is required.");
        }

        if (request.Subject is not null)
        {
            ValidateObjectRef(request.Subject, "subject");
        }

        for (var i = 0; i < request.Objects.Count; i++)
        {
            ValidateObjectRef(request.Objects[i], $"objects[{i}]");
        }
    }

    private static void ValidateObjectRef(PlatformObjectRef value, string field)
    {
        if (string.IsNullOrWhiteSpace(value.Domain)
            || string.IsNullOrWhiteSpace(value.Type)
            || string.IsNullOrWhiteSpace(value.Id))
        {
            throw PlatformException.Param($"{field} requires domain, type and id.");
        }
    }

    // ---------------- 资产 ----------------

    public async Task<Asset> CreateAssetAsync(string applicationId, AssetDraft draft, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (draft.Locations.Count == 0)
        {
            throw PlatformException.Param("At least one location is required.");
        }

        // 没有主位置时把第一个位置提升为主位置
        var locations = draft.Locations.Any(l => l.IsPrimary)
            ? draft.Locations
            : draft.Locations.Select((l, i) => l with { IsPrimary = i == 0 }).ToList();

        var assetId = AssetId.New();
        var content = string.IsNullOrEmpty(draft.ContentHash)
            ? ContentIdentity.Pending()
            : ContentIdentity.Computed(draft.ContentHash, now);

        // 文件名缺失时从主位置路径补，避免下游再猜
        var metadata = draft.Metadata ?? new AssetMetadata();
        if (metadata.FileName is null)
        {
            metadata = metadata with { FileName = Path.GetFileName(locations[0].Path) };
        }

        var asset = new Asset
        {
            AssetId = assetId,
            Content = content,
            Locations = locations,
            State = draft.InitialState,
            SourceAssetId = draft.SourceAssetId,
            Metadata = metadata,
            User = draft.User ?? new UserMetadata(),
            Libraries = draft.Libraries ?? [],
            CreatedAt = now,
            UpdatedAt = now,
            CurrentVersion = new AssetVersion
            {
                VersionId = Guid.CreateVersion7().ToString(),
                AssetId = assetId,
                VersionNumber = 1,
                ChangeReason = draft.SourceAssetId is null ? VersionChangeReason.Initial : VersionChangeReason.Derived,
                ContentSnapshot = content,
                SourceAssetId = draft.SourceAssetId,
            },
        };

        var (stored, envelope) = await PersistAssetChangeAsync(
            applicationId, asset, EventType.AssetCreated, ct);

        if (envelope is not null)
        {
            await _dispatcher.PublishAsync(envelope);
        }

        return stored;

        async Task<(Asset, EventEnvelope?)> PersistAssetChangeAsync(
            string appId, Asset value, EventType type, CancellationToken token)
        {
            return await _database.WriteAsync(async ctx =>
            {
                // 冲突检测：同一路径已登记给别的资产 → 合并拒绝
                foreach (var loc in value.Locations)
                {
                    var existingByPath = await _assets.GetByPathAsync(ctx.Connection, loc.Path);
                    if (existingByPath is not null && existingByPath.AssetId != value.AssetId)
                    {
                        throw new PlatformException(ErrorCodes.AssetAlreadyExists,
                            $"Path '{loc.Path}' is already registered to asset '{existingByPath.AssetId}'. " +
                            "Rename/move instead of creating a new identity.");
                    }
                }

                await _assets.UpsertAsync(ctx, value);

                var ev = EventFactory.Create(type, appId, BuildAssetSnapshotPayload(value), assetId: value.AssetId, contentId: value.Content.ContentId);
                if (!_loopGuard.Allow(ev))
                {
                    return (value, (EventEnvelope?)null);
                }

                var storedEv = await _events.AppendAsync(ctx, ev);
                return (value, (EventEnvelope?)storedEv);
            }, token);
        }
    }

    public async Task<Asset?> GetAssetAsync(AssetId assetId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _assets.GetAsync(conn, assetId), ct);

    public async Task<AssetLocationResolveResult?> ResolveAssetAsync(AssetId assetId, CancellationToken ct = default)
    {
        var asset = await _database.ReadAsync(conn => _assets.GetAsync(conn, assetId), ct);
        if (asset is null)
        {
            return null;
        }

        return new AssetLocationResolveResult
        {
            AssetId = asset.AssetId,
            State = asset.State,
            ContentId = asset.Content.ContentId,
            Locations = asset.Locations,
            PrimaryPath = asset.PrimaryPath,
        };
    }

    public async Task<PagedResult<Asset>> SearchAssetsAsync(AssetSearchQuery query, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _assets.SearchAsync(conn, query), ct);

    public async Task<IReadOnlyList<AssetRelationship>> GetRelationshipsAsync(AssetId assetId, CancellationToken ct = default)
    {
        var asset = await _database.ReadAsync(conn => _assets.GetAsync(conn, assetId), ct);
        return asset?.Relationships ?? [];
    }

    /// <summary>更新物理位置（移动/重命名）：Asset ID 不变，产生 AssetMoved 事件。</summary>
    public async Task<Asset> UpdateAssetLocationAsync(
        string applicationId, AssetId assetId, string newPath, string? oldPath = null,
        string? operationId = null, CancellationToken ct = default)
    {
        var updated = await _database.WriteAsync(async ctx =>
        {
            var asset = await _assets.GetAsync(ctx.Connection, assetId)
                ?? throw PlatformException.AssetNotFound(assetId) as Exception;

            var effectiveOld = oldPath ?? asset.PrimaryPath;
            var locations = asset.Locations.ToList();
            var matchIndex = locations.FindIndex(l =>
                string.Equals(l.Path, effectiveOld, StringComparison.OrdinalIgnoreCase));
            if (matchIndex < 0)
            {
                matchIndex = locations.FindIndex(l => l.IsPrimary);
            }

            if (matchIndex < 0)
            {
                throw new PlatformException(ErrorCodes.AssetLocationMissing,
                    $"No location to update for asset '{assetId}' (oldPath='{effectiveOld}').");
            }

            locations[matchIndex] = locations[matchIndex] with
            {
                Path = newPath,
                State = LocationState.Active,
                LastVerified = DateTimeOffset.UtcNow,
                IsPrimary = locations[matchIndex].IsPrimary || locations.Count == 1,
            };

            var changed = asset with
            {
                Locations = locations,
                State = AssetState.Moved,
                Metadata = asset.Metadata with { FileName = Path.GetFileName(newPath) },
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await _assets.UpsertAsync(ctx, changed);

            var ev = BuildLocationChangedEvent(
                applicationId, assetId, effectiveOld ?? string.Empty, newPath,
                operationId, asset.Content.ContentId);
            return (changed, await _events.AppendAsync(ctx, ev));
        }, ct);

        await _dispatcher.PublishAsync(updated.Item2);
        return updated.Item1;
    }

    /// <summary>元数据更新：按来源字段所有权合并；用户确认字段不被自动覆盖。</summary>
    public async Task<Asset> UpdateMetadataAsync(
        string applicationId, AssetId assetId, AssetMetadata? metadata, UserMetadata? user,
        string? idempotencyKey = null, CancellationToken ct = default)
    {
        var updated = await _database.WriteAsync(async ctx =>
        {
            var asset = await _assets.GetAsync(ctx.Connection, assetId)
                ?? throw PlatformException.AssetNotFound(assetId) as Exception;

            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                if (await _events.IdempotencyKeyExistsAsync(ctx, idempotencyKey))
                {
                    return (asset, (EventEnvelope?)null);
                }

                await _events.RecordIdempotencyKeyAsync(ctx, idempotencyKey, "metadata", assetId.Value);
            }

            var changedFields = new List<string>();
            var nextMetadata = asset.Metadata;
            var nextUser = asset.User;

            if (metadata is not null)
            {
                nextMetadata = MergeMetadata(asset.Metadata, metadata, changedFields);
            }

            if (user is not null)
            {
                nextUser = MergeUserMetadata(asset.User, user, changedFields);
            }

            var changed = asset with
            {
                Metadata = nextMetadata,
                User = nextUser,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await _assets.UpsertAsync(ctx, changed);

            var ev = EventFactory.Create(
                EventType.AssetMetadataChanged, applicationId,
                BuildPayload(new AssetMetadataChangedPayload
                {
                    AssetId = assetId,
                    SourceApplicationId = applicationId,
                    ChangedFields = changedFields,
                    FieldOwner = user is not null ? MetadataSource.User : MetadataSource.Cleaner,
                }),
                assetId: assetId);
            return (changed, (EventEnvelope?)await _events.AppendAsync(ctx, ev));
        }, ct);

        if (updated.Item2 is not null)
        {
            await _dispatcher.PublishAsync(updated.Item2);
        }

        return updated.Item1;
    }

    public async Task<Asset> CreateAssetVersionAsync(
        string applicationId, AssetId assetId, VersionChangeReason reason,
        string? newContentHash, JsonObject? processingParameters, string? processingTool,
        AssetId? sourceAssetId, string? operationId = null, string? taskId = null,
        CancellationToken ct = default)
    {
        var result = await _database.WriteAsync(async ctx =>
        {
            var asset = await _assets.GetAsync(ctx.Connection, assetId)
                ?? throw PlatformException.AssetNotFound(assetId) as Exception;

            var nextNumber = (asset.CurrentVersion?.VersionNumber ?? 0) + 1;
            var content = string.IsNullOrEmpty(newContentHash)
                ? asset.Content
                : ContentIdentity.Computed(newContentHash, DateTimeOffset.UtcNow);

            var version = new AssetVersion
            {
                VersionId = Guid.CreateVersion7().ToString(),
                AssetId = assetId,
                VersionNumber = nextNumber,
                ChangeReason = reason,
                ContentSnapshot = content,
                SourceAssetId = sourceAssetId ?? asset.SourceAssetId,
                ProcessingTool = processingTool,
                ProcessingParameters = processingParameters,
                OperationId = operationId,
                TaskId = taskId,
            };

            var changed = asset with { Content = content, CurrentVersion = version, UpdatedAt = DateTimeOffset.UtcNow };
            AssetRelationship? createdRelationship = null;
            if (sourceAssetId is not null)
            {
                createdRelationship = new AssetRelationship
                {
                    RelationshipId = Guid.CreateVersion7().ToString(),
                    FromAssetId = assetId,
                    ToAssetId = sourceAssetId.Value,
                    Kind = RelationshipKind.DerivedFrom,
                    TaskId = taskId,
                };
                changed = changed with { Relationships = [.. changed.Relationships, createdRelationship] };
            }

            await _assets.UpsertAsync(ctx, changed);

            var events = new List<EventEnvelope>
            {
                await _events.AppendAsync(ctx, EventFactory.Create(
                    EventType.AssetVersionCreated, applicationId,
                    BuildPayload(new AssetVersionCreatedPayload { AssetId = assetId, Version = version }),
                    assetId: assetId,
                    contentId: content.ContentId,
                    operationId: operationId,
                    taskId: taskId)),
            };

            // 关系是独立可查的实体（GetAssetRelationships），建了就单独通知一条，
            // 否则消费方只能靠翻版本载荷里有没有 sourceAssetId 去猜。
            if (createdRelationship is not null)
            {
                events.Add(await _events.AppendAsync(ctx, EventFactory.Create(
                    EventType.AssetRelationshipCreated, applicationId,
                    BuildPayload(new AssetRelationshipCreatedPayload { Relationship = createdRelationship }),
                    assetId: assetId,
                    contentId: content.ContentId,
                    taskId: taskId)));
            }

            return (changed, events);
        }, ct);

        foreach (var envelope in result.Item2)
        {
            await _dispatcher.PublishAsync(envelope);
        }

        return result.Item1;
    }

    /// <summary>发布派生资产（DAW → Library 场景的 1.0 形态）：新身份 + 来源关系。</summary>
    public async Task<Asset> PublishAssetAsync(
        string applicationId, string path, AssetId sourceAssetId,
        string? contentHash = null, string? displayName = null, string? tool = null,
        JsonObject? parameters = null, string? taskId = null, CancellationToken ct = default)
    {
        var draft = new AssetDraft
        {
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            ContentHash = contentHash,
            SourceAssetId = sourceAssetId,
            Metadata = displayName is null ? null : new AssetMetadata { FileName = displayName },
        };

        var created = await CreateAssetAsync(applicationId, draft, ct);
        await CreateAssetVersionAsync(
            applicationId, created.AssetId, VersionChangeReason.Derived, contentHash,
            parameters, tool, sourceAssetId, taskId: taskId, ct: ct);
        return created;
    }

    // ---------------- 公共文件身份（ADR-012） ----------------

    /// <summary>
    /// 把一个物理路径登记到资产下。幂等：同一 (资产, 路径) 重复调用返回同一 FileId / LocationId。
    /// 路径已绑定到另一个资产时拒绝改绑（返回 ASSET_FILE_PATH_CONFLICT），避免静默改写身份归属。
    /// </summary>
    public async Task<AssetFileRecord> BindAssetFileAsync(
        string applicationId, AssetFileBindRequest request, CancellationToken ct = default)
    {
        var record = await _database.WriteAsync(async ctx =>
        {
            _ = await _assets.GetAsync(ctx.Connection, request.AssetId)
                ?? throw PlatformException.AssetNotFound(request.AssetId) as Exception;

            return await _files.BindAsync(
                ctx, request.AssetId, request.Path, request.ContentHash, request.FileSize);
        }, ct);

        return record;
    }

    /// <summary>
    /// 文件迁移或重命名：FileId 不变，旧位置转历史行，新位置生成新 LocationId。
    /// 资产快照里的位置信息不在此处改写——需要同步时由调用方走 UpdateAssetLocation，
    /// 避免两套位置数据互相覆盖。
    /// </summary>
    public async Task<AssetFileRecord> MoveAssetFileAsync(
        string applicationId, AssetFileMoveRequest request, CancellationToken ct = default)
    {
        var (moved, envelope) = await _database.WriteAsync(async ctx =>
        {
            var before = await _files.GetActiveAsync(ctx.Connection, request.FileId, ctx.Transaction)
                ?? throw PlatformException.AssetFileNotFound(request.FileId) as Exception;

            var after = await _files.MoveAsync(
                ctx, request.FileId, request.NewPath, request.ContentHash, request.FileSize);

            // 调用方没表态时由平台判定，避免漏传 IsRename 就把改名误报成移动
            var isRename = request.IsRename ?? IsSameDirectory(before.Path, after.Path);

            var payload = new JsonObject
            {
                ["fileId"] = after.FileId.Value,
                ["locationId"] = after.LocationId.Value,
                ["previousLocationId"] = before.LocationId.Value,
                ["previousPath"] = before.Path,
                ["newPath"] = after.Path,
                ["isRename"] = isRename,
                ["operationId"] = request.OperationId,
            };

            var ev = EventFactory.Create(
                isRename ? EventType.AssetRenamed : EventType.AssetMoved,
                applicationId,
                payload,
                assetId: after.AssetId,
                operationId: request.OperationId);

            return (after, await _events.AppendAsync(ctx, ev));
        }, ct);

        await _dispatcher.PublishAsync(envelope);
        return moved;
    }

    /// <summary>标记文件状态（缺失 / 卷离线）。身份与历史位置不变。</summary>
    public async Task<AssetFileRecord> SetAssetFileStateAsync(
        string applicationId, FileId fileId, AssetFileState state, CancellationToken ct = default) =>
        await _database.WriteAsync(
            ctx => _files.SetStateAsync(ctx, fileId, state), ct);

    /// <summary>某资产的全部文件位置（默认含历史位置）。</summary>
    public async Task<IReadOnlyList<AssetFileRecord>> ListAssetFilesAsync(
        AssetId assetId, bool includeHistory = true, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _files.ListByAssetAsync(conn, assetId, includeHistory), ct);

    /// <summary>按路径反查当前绑定（Cleaner 独立扫描后认领已有资产的关键入口）。</summary>
    public async Task<AssetFileRecord?> GetAssetFileByPathAsync(
        string path, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _files.FindActiveByPathAsync(conn, path.Trim()), ct);

    /// <summary>无法送达的事件记录（按应用过滤）。用于离线对账，不代表事件丢失——事件本体仍在日志里。</summary>
    public async Task<IReadOnlyList<EventDeliveryFailure>> GetDeliveryFailuresAsync(
        string? applicationId = null, CancellationToken ct = default) =>
        await _database.ReadAsync(
            conn => _events.ListDeliveryFailuresAsync(conn, applicationId), ct);
    // ---------------- 操作 ----------------

    public async Task<string> ReportOperationStartedAsync(
        string applicationId, OperationType type, IReadOnlyList<AssetId>? assetIds,
        string? taskId, string? batchId, CancellationToken ct = default)
    {
        var operationId = OperationId.New().ToString();
        var record = new OperationRecord
        {
            OperationId = operationId,
            Type = type,
            SourceApplicationId = applicationId,
            Status = OperationStatus.Started,
            AssetIds = assetIds ?? [],
            TaskId = taskId,
            BatchId = batchId,
        };

        var ev = await _database.WriteAsync(async ctx =>
        {
            await _operations.InsertAsync(ctx, record);
            return await _events.AppendAsync(ctx, EventFactory.Create(
                EventType.OperationStarted, applicationId,
                BuildPayload(new OperationStartedPayload
                {
                    OperationId = operationId, Type = type, AssetIds = record.AssetIds, TaskId = taskId,
                }),
                operationId: operationId, taskId: taskId));
        }, ct);

        await _dispatcher.PublishAsync(ev);
        return operationId;
    }

    public async Task CompleteOperationAsync(
        string applicationId, string operationId, OperationStatus status,
        JsonObject? details = null, CancellationToken ct = default)
    {
        var ev = await _database.WriteAsync(async ctx =>
        {
            var record = await _operations.GetAsync(ctx.Connection, operationId)
                ?? throw new PlatformException(ErrorCodes.OperationNotFound, $"Operation '{operationId}' not found.") as Exception;

            var completed = record with
            {
                Status = status,
                CompletedAt = DateTimeOffset.UtcNow,
                Details = details,
            };
            await _operations.UpdateAsync(ctx, completed); // 主键 upsert

            var evType = status == OperationStatus.Failed ? EventType.OperationFailed : EventType.OperationCompleted;
            return await _events.AppendAsync(ctx, EventFactory.Create(
                evType, applicationId,
                BuildPayload(new OperationCompletedPayload
                {
                    OperationId = operationId, Type = record.Type, AssetIds = record.AssetIds,
                    TaskId = record.TaskId, Details = details,
                }),
                operationId: operationId, taskId: record.TaskId));
        }, ct);

        await _dispatcher.PublishAsync(ev);
    }

    // ---------------- 内部 ----------------

    private static AssetMetadata MergeMetadata(AssetMetadata current, AssetMetadata patch, List<string> changed)
    {
        var result = current;
        void Set<T>(string name, T oldValue, T newValue)
        {
            if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
            {
                changed.Add(name);
            }
        }

        Set("fileName", current.FileName, patch.FileName ?? current.FileName);
        Set("fileSize", current.FileSize, patch.FileSize ?? current.FileSize);
        Set("durationSeconds", current.DurationSeconds, patch.DurationSeconds ?? current.DurationSeconds);
        Set("sampleRate", current.SampleRate, patch.SampleRate ?? current.SampleRate);
        Set("bitDepth", current.BitDepth, patch.BitDepth ?? current.BitDepth);
        Set("channels", current.Channels, patch.Channels ?? current.Channels);
        Set("bitrate", current.Bitrate, patch.Bitrate ?? current.Bitrate);
        Set("codec", current.Codec, patch.Codec ?? current.Codec);
        Set("description", current.Description, patch.Description ?? current.Description);
        Set("language", current.Language, patch.Language ?? current.Language);
        Set("source", current.Source, patch.Source ?? current.Source);
        Set("copyright", current.Copyright, patch.Copyright ?? current.Copyright);

        result = current with
        {
            FileName = patch.FileName ?? current.FileName,
            FileSize = patch.FileSize ?? current.FileSize,
            DurationSeconds = patch.DurationSeconds ?? current.DurationSeconds,
            SampleRate = patch.SampleRate ?? current.SampleRate,
            BitDepth = patch.BitDepth ?? current.BitDepth,
            Channels = patch.Channels ?? current.Channels,
            Bitrate = patch.Bitrate ?? current.Bitrate,
            Codec = patch.Codec ?? current.Codec,
            Description = patch.Description ?? current.Description,
            Language = patch.Language ?? current.Language,
            Source = patch.Source ?? current.Source,
            Copyright = patch.Copyright ?? current.Copyright,
            Bwf = patch.Bwf ?? current.Bwf,
            Embedded = patch.Embedded ?? current.Embedded,
            Fields = patch.Fields.Count > 0 ? patch.Fields : current.Fields,
        };
        return result;
    }

    private static UserMetadata MergeUserMetadata(UserMetadata current, UserMetadata patch, List<string> changed)
    {
        if (patch.Tags.Count > 0)
        {
            changed.Add("tags");
        }

        if (patch.Category is not null)
        {
            changed.Add("category");
        }

        if (patch.Favorite != current.Favorite)
        {
            changed.Add("favorite");
        }

        if (patch.Notes is not null)
        {
            changed.Add("notes");
        }

        if (patch.DisplayName is not null)
        {
            changed.Add("displayName");
        }

        return current with
        {
            Tags = patch.Tags.Count > 0 ? patch.Tags : current.Tags,
            Category = patch.Category ?? current.Category,
            Favorite = patch.Favorite || current.Favorite,
            Notes = patch.Notes ?? current.Notes,
            DisplayName = patch.DisplayName ?? current.DisplayName,
            CollectionIds = patch.CollectionIds.Count > 0 ? patch.CollectionIds : current.CollectionIds,
        };
    }

    private static JsonObject BuildPayload<T>(T payload) =>
        JsonDefaults.ToObject(payload)!;

    /// <summary>
    /// 位置变更事件：目录没变算改名（<c>AssetRenamed</c>，带新旧文件名），目录变了才是移动（<c>AssetMoved</c>）。
    /// 消费方据此决定「只改显示名」还是「整份素材换了位置」——两者在库里要做的事并不一样。
    /// </summary>
    private static EventEnvelope BuildLocationChangedEvent(
        string applicationId, AssetId assetId, string oldPath, string newPath,
        string? operationId, string? contentId)
    {
        if (IsSameDirectory(oldPath, newPath))
        {
            return EventFactory.Create(
                EventType.AssetRenamed, applicationId,
                BuildPayload(new AssetRenamedPayload
                {
                    AssetId = assetId,
                    OldFileName = FileNameOf(oldPath),
                    NewFileName = FileNameOf(newPath),
                    OldPath = oldPath,
                    NewPath = newPath,
                    OperationId = operationId,
                }),
                assetId: assetId, contentId: contentId, operationId: operationId);
        }

        return EventFactory.Create(
            EventType.AssetMoved, applicationId,
            BuildPayload(new AssetMovedPayload
            {
                AssetId = assetId,
                OldPath = oldPath,
                NewPath = newPath,
                OperationId = operationId,
                ContentId = contentId,
            }),
            assetId: assetId, contentId: contentId, operationId: operationId);
    }

    /// <summary>
    /// 两个路径是否位于同一目录。先规范化再比，否则 <c>H:/a/x.wav</c> 与 <c>H:\a\y.wav</c>
    /// 这类纯分隔符差异会被当成「移动」。路径非法时不猜归属，保守按「移动」处理。
    /// </summary>
    private static bool IsSameDirectory(string pathA, string pathB) =>
        string.Equals(NormalizeDirectory(pathA), NormalizeDirectory(pathB), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeDirectory(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return (Path.GetDirectoryName(full) ?? string.Empty).Replace('/', '\\').TrimEnd('\\');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string FileNameOf(string path)
    {
        var name = Path.GetFileName(path);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    /// <summary>
    /// 资产写路径的通用事件载荷：统一携带完整资产快照，消费方以 <c>asset</c> 为准。
    /// 需要区分具体变更时用专属载荷类型（如 AssetMovedPayload），不要在这里按类型分叉。
    /// </summary>
    private static JsonObject BuildAssetSnapshotPayload(Asset asset) =>
        BuildPayload(new AssetCreatedPayload
        {
            AssetId = asset.AssetId,
            ContentId = asset.Content.ContentId,
            Asset = asset,
        });

    // ---------------- 本机能力说明书（v1.3 / ADR-015） ----------------

    public Task<DiscoverySummary> DiscoverToolsAsync(DiscoveryRequest request, CancellationToken ct = default) =>
        Capabilities.DiscoverAsync(request, ct);

    public Task<IReadOnlyList<ToolRecord>> ListToolsAsync(ToolQuery query, CancellationToken ct = default) =>
        Capabilities.ListAsync(query, ct);

    public async Task<ToolRecord> GetToolAsync(string toolId, CancellationToken ct = default) =>
        await Capabilities.GetAsync(toolId, ct) ?? throw PlatformException.ToolNotFound(toolId);

    public Task<IReadOnlyList<ToolVerificationResult>> VerifyToolsAsync(
        IReadOnlyList<string>? toolIds, bool allowProcessProbe, CancellationToken ct = default) =>
        Capabilities.VerifyAsync(toolIds, allowProcessProbe, ct);

    public Task<ToolCatalogDocument> GetToolCatalogAsync(ToolQuery query, CancellationToken ct = default) =>
        Capabilities.ExportAsync(query, ct);

    public Task<IReadOnlyList<ScanRunInfo>> GetScanHistoryAsync(
        int limit, string? runId, CancellationToken ct = default) =>
        Capabilities.GetScanHistoryAsync(limit, runId, ct);

    public Task<IReadOnlyList<LibraryRoot>> ListLibraryRootsAsync(CancellationToken ct = default) =>
        Capabilities.ListLibraryRootsAsync(ct);

    public Task<LibraryRoot> AddLibraryRootAsync(string path, string? label, CancellationToken ct = default) =>
        Capabilities.AddLibraryRootAsync(path, label, ct);

    public async Task<object> RemoveLibraryRootAsync(string path, CancellationToken ct = default)
    {
        var removed = await Capabilities.RemoveLibraryRootAsync(path, ct);
        if (!removed)
        {
            throw new PlatformException(ErrorCodes.LibraryRootNotFound,
                $"Library root '{path}' is not registered.");
        }

        return new { removed = true, path };
    }

    public Task<PluginProbeApplyResult> ReportPluginProbeAsync(
        PluginProbeReport report, CancellationToken ct = default) =>
        Capabilities.ApplyPluginProbeAsync(report, ct);

    private static List<string> AllMethods() =>    [
        Methods.Ping, Methods.RegisterApplication, Methods.GetPlatformInfo, Methods.CheckCompatibility,
        Methods.GetApplicationCapabilities, Methods.ListApplications, Methods.PublishDomainEvent,
        Methods.GetAsset, Methods.ResolveAsset, Methods.SearchAssets,
        Methods.GetAssetLocation, Methods.GetAssetRelationships, Methods.CreateAsset, Methods.UpdateMetadata,
        Methods.CreateAssetVersion, Methods.PublishAsset, Methods.SubscribeEvents, Methods.AcknowledgeEvent,
        Methods.CreateTask, Methods.AcceptTask, Methods.UpdateTaskStatus, Methods.CompleteTask,
        Methods.FailTask, Methods.GetTaskResult, Methods.ListPendingTasks, Methods.CancelTask,
        Methods.ReportOperation, Methods.UpdateAssetLocation,
        Methods.BindAssetFile, Methods.MoveAssetFile, Methods.ListAssetFiles,
        Methods.GetAssetFileByPath, Methods.GetDeliveryFailures,
        Methods.DiscoverTools, Methods.ListTools, Methods.GetTool, Methods.VerifyTools, Methods.GetToolCatalog,
        Methods.GetScanHistory, Methods.ListLibraryRoots, Methods.AddLibraryRoot, Methods.RemoveLibraryRoot,
        Methods.ReportPluginProbe,
    ];
}
```


## 3. `src/WEN.Audio.Protocol/ProtocolHandler.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：491 ／ sha256(前12)：`636ca46b25fe`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Security;
using WEN.Audio.Tasks;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace WEN.Audio.Protocol;

/// <summary>JsonNode 取值辅助（JsonNode 无 GetString/GetInt64，统一走 GetValue&lt;T&gt;）。</summary>
internal static class JsonNodeExt
{
    public static string? Str(this JsonNode? node) =>
        node is null ? null : node.GetValue<string?>();

    public static long? Int64(this JsonNode? node) =>
        node is null ? null : node.GetValue<long?>();

    public static JsonArray? Arr(this JsonNode? node) => node as JsonArray;

    public static JsonObject? Obj(this JsonNode? node) => node as JsonObject;
}

/// <summary>
/// JSON-RPC 方法分发：鉴权 → 反序列化参数 → 调用服务 → 序列化结果。
/// 错误统一映射：PlatformException → 平台错误码；解析失败 → InvalidParams。
/// </summary>
public sealed class ProtocolHandler
{
    private readonly PlatformServices _services;
    private readonly ApplicationRegistry _registry;
    private readonly TaskManager _taskManager;
    private readonly EventDispatcher _eventDispatcher;

    public ProtocolHandler(
        PlatformServices services,
        ApplicationRegistry registry,
        TaskManager taskManager,
        EventDispatcher eventDispatcher)
    {
        _services = services;
        _registry = registry;
        _taskManager = taskManager;
        _eventDispatcher = eventDispatcher;
    }

    public async Task<JsonRpcResponse> HandleAsync(JsonRpcRequest request, PipeConnection connection, CancellationToken ct)
    {
        try
        {
            var result = await DispatchAsync(request, connection, ct);
            return JsonRpcResponse.Success(request.Id, result);
        }
        catch (PlatformException ex)
        {
            return JsonRpcResponse.Fail(request.Id, ex.Code, ex.Message, ex.ErrorData);
        }
        catch (JsonException ex)
        {
            return JsonRpcResponse.Fail(request.Id, ErrorCodes.InvalidParams, $"Invalid params: {ex.Message}");
        }
        catch (Exception ex)
        {
            // 不静默失败：记录并返回内部错误（结构化日志由 Host 提供）
            Console.Error.WriteLine($"[Platform] Unhandled error in {request.Method}: {ex}");
            return JsonRpcResponse.Fail(request.Id, ErrorCodes.InternalError, "Internal platform error.");
        }
    }

    private async Task<JsonNode> DispatchAsync(JsonRpcRequest request, PipeConnection connection, CancellationToken ct)
    {
        var method = request.Method;

        // 匿名方法
        if (method == Methods.Ping)
        {
            return Node(new { ok = true, serverTime = DateTimeOffset.UtcNow });
        }

        if (method == Methods.GetPlatformInfo)
        {
            return Node(_services.GetPlatformInfo());
        }

        if (method == Methods.CheckCompatibility)
        {
            var req = Deserialize<CompatibilityRequest>(request.Params);
            return Node(_services.CheckCompatibility(req.ClientProtocolVersion));
        }

        if (method == Methods.RegisterApplication)
        {
            var req = Deserialize<ApplicationRegistration>(request.Params);
            var registered = await _registry.RegisterAsync(req, ct);
            connection.ApplicationId = registered.ApplicationId;
            connection.Token = registered.Token;
            return Node(new RegistrationResult
            {
                Token = registered.Token,
                Platform = _services.GetPlatformInfo(),
            });
        }

        // 以下方法需要令牌
        var token = request.Params?["token"]?.Str();
        var session = _registry.RequireSession(token);
        AuthorizationService.Authorize(session, method);

        return method switch
        {
            Methods.GetApplicationCapabilities => Node(await _services.GetApplicationCapabilitiesAsync()),
            Methods.ListApplications => Node(await _services.ListApplicationsAsync()),
            Methods.PublishDomainEvent => Node(await _services.PublishDomainEventAsync(
                session.ApplicationId, Deserialize<DomainEventPublishRequest>(request.Params), ct)),
            Methods.CreateAsset => Node(await _services.CreateAssetAsync(
                session.ApplicationId, Deserialize<AssetDraft>(request.Params), ct)),
            Methods.GetAsset => Node(await RequireAssetAsync(GetAssetId(request.Params), ct)),
            Methods.ResolveAsset => Node(await RequireResolvedAsync(GetAssetId(request.Params), ct)),
            Methods.SearchAssets => Node(await _services.SearchAssetsAsync(
                Deserialize<AssetSearchQuery>(request.Params), ct)),
            Methods.GetAssetRelationships => Node(await _services.GetRelationshipsAsync(
                GetAssetId(request.Params), ct)),
            Methods.GetAssetLocation => Node(await RequireResolvedAsync(GetAssetId(request.Params), ct)),
            Methods.UpdateAssetLocation => await HandleUpdateAssetLocation(session, request, ct),
            Methods.UpdateMetadata => Node(await _services.UpdateMetadataAsync(
                session.ApplicationId, GetAssetId(request.Params),
                Deserialize<AssetMetadata>(request.Params?["metadata"]),
                DeserializeOrNull<UserMetadata>(request.Params?["user"]),
                request.Params?["idempotencyKey"]?.Str(), ct)),
            Methods.CreateAssetVersion => Node(await HandleCreateAssetVersion(session, request, ct)),
            Methods.PublishAsset => Node(await HandlePublishAsset(session, request, ct)),
            Methods.SubscribeEvents => await HandleSubscribeAsync(session, connection, request, ct),
            Methods.AcknowledgeEvent => await HandleAcknowledgeAsync(session, request, ct),

            Methods.CreateTask => Node(await _taskManager.CreateAsync(
                session.ApplicationId, Deserialize<TaskCreateRequest>(request.Params), ct)),
            Methods.AcceptTask => Node(await _taskManager.AcceptAsync(
                session.ApplicationId, GetTaskId(request.Params), ct)),
            Methods.UpdateTaskStatus => Node(await _taskManager.UpdateStatusAsync(
                session.ApplicationId, GetTaskId(request.Params),
                Enum.Parse<TaskStatus>(request.Params?["status"]?.Str() ?? throw PlatformException.Param("status required")),
                request.Params?["waitingReason"]?.Str(), ct)),
            Methods.CompleteTask => await HandleCompleteTask(session, request, ct),
            Methods.FailTask => Node(await _taskManager.FailAsync(                session.ApplicationId, GetTaskId(request.Params),
                Deserialize<TaskError>(request.Params?["error"]), ct)),
            Methods.CancelTask => Node(await _taskManager.CancelAsync(
                session.ApplicationId, GetTaskId(request.Params),
                request.Params?["reason"]?.Str(), ct)),
            // 任务读取限定参与方（ADR-014）
            Methods.GetTaskResult => Node(await _taskManager.GetForParticipantAsync(
                session.ApplicationId, GetTaskId(request.Params), ct)),
            Methods.ListPendingTasks => Node(await _taskManager.ListPendingAsync(session.ApplicationId, ct)),

            Methods.ReportOperation => await HandleReportOperation(session, request, ct),

            // v1.2 公共文件身份（ADR-012）
            Methods.BindAssetFile => Node(await _services.BindAssetFileAsync(
                session.ApplicationId, Deserialize<AssetFileBindRequest>(request.Params), ct)),
            Methods.MoveAssetFile => Node(await _services.MoveAssetFileAsync(
                session.ApplicationId, Deserialize<AssetFileMoveRequest>(request.Params), ct)),
            Methods.ListAssetFiles => Node(await _services.ListAssetFilesAsync(
                GetAssetId(request.Params),
                request.Params?["includeHistory"] is not { } includeHistory
                    || includeHistory.GetValue<bool>(),
                ct)),
            Methods.GetAssetFileByPath => await HandleGetAssetFileByPath(request, ct),
            Methods.GetDeliveryFailures => Node(await _services.GetDeliveryFailuresAsync(
                request.Params?["applicationId"]?.Str(), ct)),

            // v1.3 本机能力说明书（ADR-015）
            Methods.DiscoverTools => Node(await HandleDiscoverToolsAsync(request, ct)),
            Methods.ListTools => Node(await _services.ListToolsAsync(ToolQuery(request.Params), ct)),
            Methods.GetTool => Node(await _services.GetToolAsync(
                request.Params?["toolId"]?.Str() ?? throw PlatformException.Param("toolId required"), ct)),
            Methods.VerifyTools => Node(await _services.VerifyToolsAsync(
                GetStringArray(request.Params?["toolIds"]),
                request.Params?["allowProcessProbe"] is { } probe && probe.GetValue<bool>(),
                ct)),
            Methods.GetToolCatalog => Node(await _services.GetToolCatalogAsync(ToolQuery(request.Params), ct)),

            // v1.4 扫描历史 / 音源库根目录 / 插件探测上报
            Methods.GetScanHistory => Node(await _services.GetScanHistoryAsync(
                request.Params?["limit"]?.Int64() is { } limit ? (int)limit : 10,
                request.Params?["runId"]?.Str(), ct)),
            Methods.ListLibraryRoots => Node(await _services.ListLibraryRootsAsync(ct)),
            Methods.AddLibraryRoot => Node(await _services.AddLibraryRootAsync(
                request.Params?["path"]?.Str() ?? throw PlatformException.Param("path required"),
                request.Params?["label"]?.Str(), ct)),
            Methods.RemoveLibraryRoot => Node(await _services.RemoveLibraryRootAsync(
                request.Params?["path"]?.Str() ?? throw PlatformException.Param("path required"), ct)),
            Methods.ReportPluginProbe => Node(await HandleReportPluginProbeAsync(session, request, ct)),

            _ => throw new PlatformException(ErrorCodes.MethodNotFound, $"Unknown method '{method}'."),
        };
    }

    /// <summary>
    /// 插件探测上报。两条硬规则：
    /// 1. ReportedBy 一律取会话的应用 ID，**不信任调用方自报**——否则谁都能冒充 Audio Bus；
    /// 2. 上报即记账，匹配不到插件不算错误（可能还没扫描），但要如实告诉调用方。
    /// </summary>
    private async Task<JsonNode> HandleReportPluginProbeAsync(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var payload = Deserialize<PluginProbeRequest>(request.Params);
        var report = new PluginProbeReport
        {
            // 不信任调用方自报的身份：一律用会话里的应用 ID。
            ReportedBy = session.ApplicationId,
            ToolId = payload.ToolId,
            Cid = payload.Cid,
            Name = payload.Name,
            Load = payload.Load,
            ParametersReadable = payload.ParametersReadable,
            ParametersWritable = payload.ParametersWritable,
            AudioProcessed = payload.AudioProcessed,
            AutomationVerified = payload.AutomationVerified,
            Notes = payload.Notes,
            ReportedAt = DateTimeOffset.UtcNow,
        };

        return Node(await _services.ReportPluginProbeAsync(report, ct));
    }

    private async Task<JsonNode> HandleDiscoverToolsAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var payload = DeserializeOrNull<DiscoveryRequest>(request.Params) ?? new DiscoveryRequest();

        // 允许 Kinds 用字符串数组传入（线格式友好），否则按枚举解析。
        var kinds = GetStringArray(request.Params?["kinds"])?
            .Select(k => Enum.TryParse<ToolKind>(k, ignoreCase: true, out var kind) ? kind : (ToolKind?)null)
            .Where(k => k is not null)
            .Select(k => k!.Value)
            .ToList();

        return Node(await _services.DiscoverToolsAsync(payload with
        {
            Kinds = kinds is { Count: > 0 } ? kinds : payload.Kinds,
        }, ct));
    }

    /// <summary>线格式的查询条件：只取认识的字段，token 等协议字段忽略。</summary>
    private static ToolQuery ToolQuery(JsonObject? parameters)
    {
        if (parameters is null)
        {
            return new ToolQuery();
        }

        var kinds = GetStringArray(parameters["kinds"])?
            .Select(k => Enum.TryParse<ToolKind>(k, ignoreCase: true, out var kind) ? kind : (ToolKind?)null)
            .Where(k => k is not null)
            .Select(k => k!.Value)
            .ToList() ?? [];

        var states = GetStringArray(parameters["states"])?
            .Select(s => Enum.TryParse<ToolState>(s, ignoreCase: true, out var state) ? state : (ToolState?)null)
            .Where(s => s is not null)
            .Select(s => s!.Value)
            .ToList() ?? [];

        VerificationLevel? minLevel = parameters["minLevel"]?.Str() is { } minText &&
                                      Enum.TryParse<VerificationLevel>(minText, ignoreCase: true, out var parsedLevel)
            ? parsedLevel
            : null;

        RiskLevel? maxRisk = parameters["maxRisk"]?.Str() is { } riskText &&
                             Enum.TryParse<RiskLevel>(riskText, ignoreCase: true, out var parsedRisk)
            ? parsedRisk
            : null;

        return new ToolQuery
        {
            Kinds = kinds,
            States = states,
            MinLevel = minLevel,
            MaxRisk = maxRisk,
            Text = parameters["text"]?.Str(),
            Limit = parameters["limit"]?.Int64() is { } limit ? (int)limit : 200,
            Offset = parameters["offset"]?.Int64() is { } offset ? (int)offset : 0,
        };
    }

    private static IReadOnlyList<string>? GetStringArray(JsonNode? node) =>
        node is JsonArray array
            ? array.Select(e => e?.GetValue<string>())
                   .Where(s => !string.IsNullOrWhiteSpace(s))
                   .Select(s => s!)
                   .ToList()
            : null;

    private async Task<JsonNode> HandleGetAssetFileByPath(JsonRpcRequest request, CancellationToken ct)
    {
        var path = request.Params?["path"]?.Str()
            ?? throw PlatformException.Param("path required");
        var file = await _services.GetAssetFileByPathAsync(path, ct);
        return Node(new { found = file is not null, file });
    }

    private async Task<JsonNode> HandleSubscribeAsync(
        ApplicationSession session, PipeConnection connection, JsonRpcRequest request, CancellationToken ct)
    {
        connection.IsSubscribed = true;
        _eventDispatcher.Subscribe(connection.ConnectionId, new EventSubscription
        {
            ApplicationId = session.ApplicationId,
            Deliver = envelope => SendEventAsync(connection, envelope, ct),
        });

        // 补拉断线期间事件（至少一次）
        var missed = await _eventDispatcher.GetMissedAsync(session.ApplicationId, ct);
        foreach (var envelope in missed)
        {
            await SendEventAsync(connection, envelope, ct);
        }

        var lastDelivered = missed.Count > 0
            ? missed[^1].Sequence
            : await _eventDispatcher.GetCursorAsync(session.ApplicationId, ct);
        return Node(new { subscribed = true, applicationId = session.ApplicationId, lastDeliveredSequence = lastDelivered });
    }

    private static Task SendEventAsync(PipeConnection connection, EventEnvelope envelope, CancellationToken ct)
    {
        var notification = new JsonRpcNotification
        {
            Method = NotificationMethods.PlatformEvent,
            Params = JsonSerializer.SerializeToNode(envelope, JsonDefaults.Wire)!.AsObject(),
        };
        return connection.SendAsync(JsonSerializer.Serialize(notification, JsonDefaults.Wire), ct);
    }

    /// <summary>
    /// 连接关闭时的统一清理：取消事件订阅、回收会话令牌。
    /// 由协议层负责，传输层不必同时依赖事件派发器与注册表。
    /// </summary>
    public void OnConnectionClosed(PipeConnection connection)
    {
        _eventDispatcher.Unsubscribe(connection.ConnectionId);
        _registry.Unregister(connection.Token);
    }

    private async Task<JsonNode> HandleAcknowledgeAsync(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var sequence = request.Params?["sequence"]?.Int64()
            ?? throw PlatformException.Param("sequence required");
        await _eventDispatcher.AcknowledgeAsync(session.ApplicationId, sequence, ct);
        return Node(new { acknowledged = true, sequence });
    }

    private async Task<JsonNode> HandleCompleteTask(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var result = Deserialize<TaskResult>(request.Params?["result"]);
        var idempotencyKey = request.Params?["idempotencyKey"]?.Str();
        var (task, _) = await _taskManager.CompleteAsync(
            session.ApplicationId, GetTaskId(request.Params), result, idempotencyKey, ct);
        return Node(task);
    }

    private async Task<JsonNode> HandleUpdateAssetLocation(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var asset = await _services.UpdateAssetLocationAsync(
            session.ApplicationId,
            GetAssetId(request.Params),
            request.Params?["newPath"]?.Str() ?? throw PlatformException.Param("newPath required"),
            request.Params?["oldPath"]?.Str(),
            request.Params?["operationId"]?.Str(),
            ct);
        return Node(asset);
    }

    private async Task<JsonNode> HandleCreateAssetVersion(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var asset = await _services.CreateAssetVersionAsync(
            session.ApplicationId,
            GetAssetId(request.Params),
            Enum.Parse<VersionChangeReason>(request.Params?["reason"]?.Str() ?? nameof(VersionChangeReason.MetadataChanged)),
            request.Params?["contentHash"]?.Str(),
            request.Params?["processingParameters"] as JsonObject,
            request.Params?["processingTool"]?.Str(),
            AssetId.TryParse(request.Params?["sourceAssetId"]?.Str(), out var src) ? src : null,
            request.Params?["operationId"]?.Str(),
            request.Params?["taskId"]?.Str(),
            ct);
        return Node(asset);
    }

    private async Task<JsonNode> HandlePublishAsset(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var asset = await _services.PublishAssetAsync(
            session.ApplicationId,
            request.Params?["path"]?.Str() ?? throw PlatformException.Param("path required"),
            GetAssetId(request.Params),
            request.Params?["contentHash"]?.Str(),
            request.Params?["displayName"]?.Str(),
            request.Params?["tool"]?.Str(),
            request.Params?["parameters"] as JsonObject,
            request.Params?["taskId"]?.Str(),
            ct);
        return Node(asset);
    }

    private async Task<JsonNode> HandleReportOperation(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        // 完成分支（operationId 存在 → CompleteOperation）必须先于开始分支判定：
        // CompleteOperation 只发送 operationId/status/details，不含 operationType。
        if (request.Params?["operationId"]?.Str() is { } existingOperationId)
        {
            var status = Enum.Parse<OperationStatus>(
                request.Params?["status"]?.Str() ?? nameof(OperationStatus.Completed));
            await _services.CompleteOperationAsync(
                session.ApplicationId, existingOperationId, status,
                request.Params?["details"] as JsonObject, ct);
            return Node(new { operationId = existingOperationId });
        }

        var type = Enum.Parse<OperationType>(
            request.Params?["operationType"]?.Str() ?? throw PlatformException.Param("operationType required"));
        var assetIds = (request.Params?["assetIds"] as JsonArray)?
            .Select(e => AssetId.Parse(e?.Str() ?? string.Empty)).ToList() ?? [];
        var taskId = request.Params?["taskId"]?.Str();
        var batchId = request.Params?["batchId"]?.Str();

        var operationId = await _services.ReportOperationStartedAsync(
            session.ApplicationId, type, assetIds, taskId, batchId, ct);
        return Node(new { operationId });
    }

    // ---------------- 参数解析助手 ----------------

    private async Task<Asset> RequireAssetAsync(AssetId assetId, CancellationToken ct) =>
        await _services.GetAssetAsync(assetId, ct) ?? throw PlatformException.AssetNotFound(assetId);

    private async Task<AssetLocationResolveResult> RequireResolvedAsync(AssetId assetId, CancellationToken ct) =>
        await _services.ResolveAssetAsync(assetId, ct) ?? throw PlatformException.AssetNotFound(assetId);

    private static AssetId GetAssetId(JsonObject? parameters) =>
        AssetId.Parse(parameters?["assetId"]?.Str()
            ?? throw PlatformException.Param("assetId required"));

    private static string GetTaskId(JsonObject? parameters) =>
        parameters?["taskId"]?.Str()
        ?? throw PlatformException.Param("taskId required");

    private static T Deserialize<T>(JsonNode? node) =>
        node.Deserialize<T>(JsonDefaults.Wire)
        ?? throw PlatformException.Param($"Missing required payload for {typeof(T).Name}.");

    private static T? DeserializeOrNull<T>(JsonNode? node) =>
        node is null ? default : node.Deserialize<T>(JsonDefaults.Wire);

    private static JsonNode Node<T>(T value) =>
        JsonSerializer.SerializeToNode(value, JsonDefaults.Wire)!;
}

/// <summary>
/// 插件探测上报的线格式。与 <see cref="PluginProbeReport"/> 分开是刻意的：
/// ReportedBy 由 Host 从会话注入，不接受客户端填写，所以线上 DTO 里没有这个字段。
/// </summary>
public sealed record PluginProbeRequest
{
    public string? ToolId { get; init; }

    public string? Cid { get; init; }

    public string? Name { get; init; }

    public PluginLoadOutcome Load { get; init; } = PluginLoadOutcome.NotAttempted;

    public bool? ParametersReadable { get; init; }

    public bool? ParametersWritable { get; init; }

    public bool? AudioProcessed { get; init; }

    public bool? AutomationVerified { get; init; }

    public string? Notes { get; init; }
}

public sealed record CompatibilityRequest
{
    public required string ClientProtocolVersion { get; init; }
}
```


## 4. `src/WEN.Audio.Security/Security.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：250 ／ sha256(前12)：`6b3ad5d331ed`

```csharp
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
```


## 5. `src/WEN.Audio.SDK/PlatformClient.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：495 ／ sha256(前12)：`52dc950dc0bc`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace WEN.Audio.SDK;

/// <summary>
/// WEN Audio Platform 公共客户端 SDK。
/// 连接 → 注册 → 资产/任务 API + 事件订阅。协议语言无关，本 SDK 为 .NET 首发实现（ADR-008）。
/// </summary>
public sealed class PlatformClient : IAsyncDisposable
{
    private readonly SdkOptions _options;
    private readonly PipeTransport _transport;
    private readonly SemaphoreSlim _callGate = new(1, 1);
    private string? _token;
    private string? _eventToken;
    private PipeTransport? _eventTransport;

    public PlatformClient(SdkOptions options)
    {
        _options = options;
        _transport = new PipeTransport(options.PipeName);
    }

    public PlatformInfo? Platform { get; private set; }

    public string ApplicationId => _options.ApplicationId;

    public IReadOnlyList<DomainDeclaration> DeclaredDomains => _options.Domains;

    public IReadOnlyList<CapabilityDeclaration> DeclaredCapabilities => _options.CapabilityDeclarations;

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    public string? Token => _token;

    public bool IsConnected => _transport.IsConnected;

    /// <summary>连接并注册（可选兼容性检查）。</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        State = ConnectionState.Connecting;
        await _transport.ConnectAsync(_options.HostExecutablePath, _options.AutoStartHost, _options.ConnectTimeoutMs);

        var result = await RegisterAsync(_transport, ct);
        _token = result.Token;
        Platform = result.Platform;

        var compatibility = await CheckCompatibilityAsync(_options.ClientProtocolVersion, ct);
        if (!compatibility.Compatible)
        {
            State = ConnectionState.Unavailable;
            throw new PlatformCallException(ErrorCodes.VersionIncompatible,
                compatibility.Reason ?? "Version incompatible.");
        }

        State = ConnectionState.Connected;
    }

    // ---------------- 平台 ----------------

    public async Task<PlatformInfo> GetPlatformInfoAsync(CancellationToken ct = default) =>
        await CallAsync<PlatformInfo>(Methods.GetPlatformInfo, null, ct);

    public async Task<CompatibilityResult> CheckCompatibilityAsync(string clientProtocolVersion, CancellationToken ct = default) =>
        await CallAsync<CompatibilityResult>(Methods.CheckCompatibility,
            new { clientProtocolVersion }, ct);

    public async Task<IReadOnlyList<ApplicationCapabilities>> GetApplicationCapabilitiesAsync(CancellationToken ct = default) =>
        await CallAsync<List<ApplicationCapabilities>>(Methods.GetApplicationCapabilities,
            TokenParams(), ct);

    /// <summary>v1.1 应用发现：身份、域、能力声明与协议版本。</summary>
    public async Task<IReadOnlyList<ApplicationCapabilities>> ListApplicationsAsync(CancellationToken ct = default) =>
        await CallAsync<List<ApplicationCapabilities>>(Methods.ListApplications,
            TokenParams(), ct);

    /// <summary>Host 是否支持某方法（用于 1.0/1.1 混合环境探测）。</summary>
    public bool SupportsMethod(string method) =>
        Platform?.SupportedMethods.Contains(method, StringComparer.Ordinal) == true;

    /// <summary>Host 是否声明某协议特性。</summary>
    public bool SupportsFeature(string feature) =>
        Platform?.ProtocolFeatures.Contains(feature, StringComparer.Ordinal) == true;

    // ---------------- 本机能力说明书（v1.3 / ADR-015） ----------------

    /// <summary>触发一轮本机能力扫描（需要 platform.capability.discover 声明）。</summary>
    public async Task<DiscoverySummary> DiscoverToolsAsync(
        DiscoveryRequest? request = null, CancellationToken ct = default) =>
        await CallAsync<DiscoverySummary>(Methods.DiscoverTools,
            TokenParams(request ?? new DiscoveryRequest()), ct);

    /// <summary>查询能力说明书条目（需要 platform.capability.read 声明）。</summary>
    public async Task<IReadOnlyList<ToolRecord>> ListToolsAsync(
        ToolQuery? query = null, CancellationToken ct = default) =>
        await CallAsync<List<ToolRecord>>(Methods.ListTools,
            TokenParams(query ?? new ToolQuery()), ct);

    public async Task<ToolRecord> GetToolAsync(string toolId, CancellationToken ct = default) =>
        await CallAsync<ToolRecord>(Methods.GetTool, TokenParams(new { toolId }), ct);

    /// <summary>
    /// 重新验证（需要 platform.capability.verify 声明）。
    /// toolIds 为空表示验证全部；allowProcessProbe 为 true 时才会真正启动 CLI 工具探测。
    /// </summary>
    public async Task<IReadOnlyList<ToolVerificationResult>> VerifyToolsAsync(
        IReadOnlyList<string>? toolIds = null, bool allowProcessProbe = false, CancellationToken ct = default) =>
        await CallAsync<List<ToolVerificationResult>>(Methods.VerifyTools,
            TokenParams(new { toolIds, allowProcessProbe }), ct);

    /// <summary>拉取整份能力说明书（Library / Sound Designer 的主入口）。</summary>
    public async Task<ToolCatalogDocument> GetToolCatalogAsync(
        ToolQuery? query = null, CancellationToken ct = default) =>
        await CallAsync<ToolCatalogDocument>(Methods.GetToolCatalog,
            TokenParams(query ?? new ToolQuery()), ct);

    // ---------------- 扫描历史 / 音源库 / 插件探测（v1.4） ----------------

    /// <summary>最近若干次扫描的账；给定 runId 时返回该次的逐条变化。</summary>
    public async Task<IReadOnlyList<ScanRunInfo>> GetScanHistoryAsync(
        int limit = 10, string? runId = null, CancellationToken ct = default) =>
        await CallAsync<List<ScanRunInfo>>(Methods.GetScanHistory,
            TokenParams(new { limit, runId }), ct);

    public async Task<IReadOnlyList<LibraryRoot>> ListLibraryRootsAsync(CancellationToken ct = default) =>
        await CallAsync<List<LibraryRoot>>(Methods.ListLibraryRoots, TokenParams(), ct);

    /// <summary>添加音源库根目录（需要 platform.capability.configure）。</summary>
    public async Task<LibraryRoot> AddLibraryRootAsync(
        string path, string? label = null, CancellationToken ct = default) =>
        await CallAsync<LibraryRoot>(Methods.AddLibraryRoot, TokenParams(new { path, label }), ct);

    public async Task RemoveLibraryRootAsync(string path, CancellationToken ct = default) =>
        await CallAsync<JsonObject>(Methods.RemoveLibraryRoot, TokenParams(new { path }), ct);

    /// <summary>
    /// 上报插件探测结果（需要 platform.capability.verify）。
    /// 由具备安全宿主能力的产品调用——目前是 WEN Audio Bus。
    /// reportedBy 由 Host 从会话注入，客户端无需也不能指定。
    /// </summary>
    public async Task<PluginProbeApplyResult> ReportPluginProbeAsync(
        PluginProbeReport report, CancellationToken ct = default) =>
        await CallAsync<PluginProbeApplyResult>(Methods.ReportPluginProbe, TokenParams(new
        {
            toolId = report.ToolId,
            cid = report.Cid,
            name = report.Name,
            load = report.Load,
            parametersReadable = report.ParametersReadable,
            parametersWritable = report.ParametersWritable,
            audioProcessed = report.AudioProcessed,
            automationVerified = report.AutomationVerified,
            notes = report.Notes,
        }), ct);

    // ---------------- 资产 ----------------

    public async Task<Asset> CreateAssetAsync(AssetDraft draft, CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.CreateAsset, TokenParams(draft), ct);

    public async Task<Asset> GetAssetAsync(AssetId assetId, CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.GetAsset, TokenParams(new { assetId = assetId.Value }), ct);

    public async Task<AssetLocationResolveResult> ResolveAssetAsync(AssetId assetId, CancellationToken ct = default) =>
        await CallAsync<AssetLocationResolveResult>(Methods.ResolveAsset, TokenParams(new { assetId = assetId.Value }), ct);

    public async Task<PagedResult<Asset>> SearchAssetsAsync(AssetSearchQuery query, CancellationToken ct = default) =>
        await CallAsync<PagedResult<Asset>>(Methods.SearchAssets, TokenParams(query), ct);

    public async Task<IReadOnlyList<AssetRelationship>> GetAssetRelationshipsAsync(AssetId assetId, CancellationToken ct = default) =>
        await CallAsync<List<AssetRelationship>>(Methods.GetAssetRelationships,
            TokenParams(new { assetId = assetId.Value }), ct);

    public async Task<Asset> UpdateAssetLocationAsync(
        AssetId assetId, string newPath, string? oldPath = null, string? operationId = null, CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.UpdateAssetLocation,
            TokenParams(new { assetId = assetId.Value, newPath, oldPath, operationId }), ct);

    public async Task<Asset> UpdateMetadataAsync(
        AssetId assetId, AssetMetadata? metadata = null, UserMetadata? user = null,
        string? idempotencyKey = null, CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.UpdateMetadata,
            TokenParams(new { assetId = assetId.Value, metadata, user, idempotencyKey }), ct);

    public async Task<Asset> CreateAssetVersionAsync(
        AssetId assetId, VersionChangeReason reason, string? contentHash = null,
        JsonObject? processingParameters = null, string? processingTool = null,
        AssetId? sourceAssetId = null, string? operationId = null, string? taskId = null,
        CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.CreateAssetVersion,
            TokenParams(new
            {
                assetId = assetId.Value,
                reason = reason.ToString(),
                contentHash,
                processingParameters,
                processingTool,
                sourceAssetId = sourceAssetId?.Value,
                operationId,
                taskId,
            }), ct);

    public async Task<Asset> PublishAssetAsync(
        string path, AssetId sourceAssetId, string? contentHash = null, string? displayName = null,
        string? tool = null, JsonObject? parameters = null, string? taskId = null, CancellationToken ct = default) =>
        await CallAsync<Asset>(Methods.PublishAsset,
            TokenParams(new
            {
                path,
                sourceAssetId = sourceAssetId.Value,
                contentHash, displayName, tool, parameters, taskId,
            }), ct);

    // ---------------- 公共文件身份（v1.2 / ADR-012） ----------------

    /// <summary>把一个物理路径登记到资产下（幂等）。同一资产+路径重复调用返回同一身份。</summary>
    public async Task<AssetFileRecord> BindAssetFileAsync(
        AssetId assetId, string path, string? contentHash = null, long? fileSize = null,
        CancellationToken ct = default) =>
        await CallAsync<AssetFileRecord>(Methods.BindAssetFile,
            TokenParams(new { assetId = assetId.Value, path, contentHash, fileSize }), ct);

    /// <summary>迁移或重命名：FileId 不变，位置与 LocationId 更新。</summary>
    public async Task<AssetFileRecord> MoveAssetFileAsync(
        FileId fileId, string newPath, bool? isRename = null, string? operationId = null,
        string? contentHash = null, long? fileSize = null, CancellationToken ct = default) =>
        await CallAsync<AssetFileRecord>(Methods.MoveAssetFile,
            TokenParams(new
            {
                fileId = fileId.Value, newPath, isRename, operationId, contentHash, fileSize,
            }), ct);

    public async Task<IReadOnlyList<AssetFileRecord>> ListAssetFilesAsync(
        AssetId assetId, bool includeHistory = true, CancellationToken ct = default) =>
        await CallAsync<List<AssetFileRecord>>(Methods.ListAssetFiles,
            TokenParams(new { assetId = assetId.Value, includeHistory }), ct) ?? [];

    /// <summary>按路径反查当前绑定。用于 Cleaner 独立扫描后认领 Library 已有资产。</summary>
    public async Task<AssetFileLookup> GetAssetFileByPathAsync(string path, CancellationToken ct = default) =>
        await CallAsync<AssetFileLookup>(Methods.GetAssetFileByPath, TokenParams(new { path }), ct)
        ?? new AssetFileLookup();

    /// <summary>无法送达的事件记录（离线对账用）。事件本体仍在日志中，重连后按游标补拉。</summary>
    public async Task<IReadOnlyList<EventDeliveryFailure>> GetDeliveryFailuresAsync(
        string? applicationId = null, CancellationToken ct = default) =>
        await CallAsync<List<EventDeliveryFailure>>(Methods.GetDeliveryFailures,
            TokenParams(new { applicationId }), ct) ?? [];

    // ---------------- 通用域（v1.1） ----------------

    /// <summary>发布通用领域事件；不要求 Asset ID。</summary>
    public async Task<EventEnvelope> PublishDomainEventAsync(
        DomainEventPublishRequest request, CancellationToken ct = default) =>
        await CallAsync<EventEnvelope>(Methods.PublishDomainEvent, TokenParams(request), ct);

    /// <summary>创建通用领域任务（Type=DomainTask，使用 InputObjects 而非 Asset ID）。</summary>
    public async Task<TaskRecord> CreateDomainTaskAsync(
        string targetApplicationId,
        string taskName,
        string domain,
        IReadOnlyList<PlatformObjectRef>? inputObjects = null,
        JsonObject? parameters = null,
        string? correlationId = null,
        string? parentTaskId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        await CreateTaskAsync(new TaskCreateRequest
        {
            Type = TaskType.DomainTask,
            Domain = domain,
            TaskName = taskName,
            TargetApplicationId = targetApplicationId,
            InputObjects = inputObjects ?? [],
            Parameters = parameters,
            CorrelationId = correlationId,
            ParentTaskId = parentTaskId,
            IdempotencyKey = idempotencyKey,
        }, ct);

    /// <summary>
    /// 通用方法调用逃生舱：调用 Host 已声明支持但本 SDK 尚未强类型化的方法。
    /// 仍经过 Host 的令牌与能力授权；仅建议在版本探测后使用。
    /// </summary>
    public async Task<T> InvokeAsync<T>(string method, object? parameters = null, CancellationToken ct = default)
    {
        var jsonParams = JsonDefaults.ToObject(parameters);

        if (_token is not null)
        {
            jsonParams ??= new JsonObject();
            if (!jsonParams.ContainsKey("token"))
            {
                jsonParams["token"] = _token;
            }
        }

        return await CallAsync<T>(method, jsonParams, ct);
    }

    // ---------------- 任务 ----------------

    public async Task<TaskRecord> CreateTaskAsync(TaskCreateRequest request, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.CreateTask, TokenParams(request), ct);

    public async Task<TaskRecord> AcceptTaskAsync(string taskId, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.AcceptTask, TokenParams(new { taskId }), ct);

    public async Task<TaskRecord> UpdateTaskStatusAsync(
        string taskId, TaskStatus status, string? waitingReason = null, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.UpdateTaskStatus,
            TokenParams(new { taskId, status = status.ToString(), waitingReason }), ct);

    public async Task<TaskRecord> CompleteTaskAsync(
        string taskId, TaskResult result, string? idempotencyKey = null, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.CompleteTask,
            TokenParams(new { taskId, result, idempotencyKey }), ct);

    public async Task<TaskRecord> FailTaskAsync(string taskId, TaskError error, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.FailTask, TokenParams(new { taskId, error }), ct);

    public async Task<TaskRecord> CancelTaskAsync(string taskId, string? reason = null, CancellationToken ct = default) =>
        await CallAsync<TaskRecord>(Methods.CancelTask, TokenParams(new { taskId, reason }), ct);

    public async Task<TaskRecord?> GetTaskAsync(string taskId, CancellationToken ct = default) =>
        await CallAsync<TaskRecord?>(Methods.GetTaskResult, TokenParams(new { taskId }), ct);

    public async Task<IReadOnlyList<TaskRecord>> ListPendingTasksAsync(CancellationToken ct = default) =>
        await CallAsync<List<TaskRecord>>(Methods.ListPendingTasks, TokenParams(), ct);

    // ---------------- 操作 ----------------

    public async Task<string> ReportOperationStartedAsync(
        OperationType type, IReadOnlyList<AssetId>? assetIds = null, string? taskId = null,
        string? batchId = null, CancellationToken ct = default)
    {
        var result = await CallAsync<JsonObject>(Methods.ReportOperation,
            TokenParams(new
            {
                operationType = type.ToString(),
                assetIds = assetIds?.Select(a => a.Value).ToArray(),
                taskId, batchId,
            }), ct);
        return result["operationId"]?.GetValue<string>() ?? string.Empty;
    }

    public async Task CompleteOperationAsync(
        string operationId, OperationStatus status, JsonObject? details = null, CancellationToken ct = default)
    {
        await CallAsync<JsonObject>(Methods.ReportOperation,
            TokenParams(new { operationId, status = status.ToString(), details }), ct);
    }

    // ---------------- 事件 ----------------

    /// <summary>订阅事件流：独立连接 + 后台读取；自动补拉断线事件。</summary>
    public async Task SubscribeEventsAsync(Func<EventEnvelope, Task> handler, CancellationToken ct = default)
    {
        if (_eventTransport is not null)
        {
            throw new InvalidOperationException("Events are already subscribed on this client.");
        }

        var eventTransport = new PipeTransport(_options.PipeName);
        try
        {
            await eventTransport.ConnectAsync(_options.HostExecutablePath, _options.AutoStartHost, _options.ConnectTimeoutMs);

            // 注册必须发生在事件连接上：令牌与会话一一对应。若用主管道注册、
            // 再把主管道令牌拿到事件管道上订阅，Host 会判为未注册（此前的实际缺陷）。
            var registration = await RegisterAsync(eventTransport, ct);
            _eventToken = registration.Token;
            _eventTransport = eventTransport;

            // 先挂通知处理器，再发 subscribe：服务端在处理 subscribe 时会立即推送
            // 断线期间的补拉事件，若处理器晚于响应挂载，补拉通知会在窗口期内被丢弃
            // （consumer-offline 场景曾经因此丢事件）。
            eventTransport.NotificationReceived += (_, notification) =>
            {
                if (notification["method"]?.GetValue<string>() != NotificationMethods.PlatformEvent)
                {
                    return;
                }

                var envelope = notification["params"]?.Deserialize<EventEnvelope>(JsonDefaults.Wire);
                if (envelope is not null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await handler(envelope);
                            await AcknowledgeEventAsync(envelope.Sequence);
                        }
                        catch
                        {
                            // 处理失败不 ACK：重连后按游标重投（至少一次 + 消费者幂等）
                        }
                    }, CancellationToken.None);
                }
            };

            await eventTransport.CallAsync(
                Methods.SubscribeEvents, new JsonObject { ["token"] = _eventToken }, ct);
        }
        catch
        {
            _eventTransport = null;
            _eventToken = null;
            await eventTransport.DisposeAsync();
            throw;
        }
    }

    public async Task AcknowledgeEventAsync(long sequence, CancellationToken ct = default)
    {
        var transport = _eventTransport ?? _transport;
        var token = _eventToken ?? _token;
        var parameters = new JsonObject
        {
            ["token"] = token,
            ["sequence"] = sequence,
        };
        await transport.CallAsync(Methods.AcknowledgeEvent, parameters, ct);
    }

    // ---------------- 内部 ----------------

    /// <summary>在指定连接上完成注册。每个连接都要独立注册，令牌不可跨连接复用。</summary>
    private async Task<RegistrationResult> RegisterAsync(PipeTransport transport, CancellationToken ct)
    {
        var registration = new ApplicationRegistration
        {
            ApplicationId = _options.ApplicationId,
            DisplayName = _options.DisplayName,
            Version = _options.Version,
            Kind = _options.Kind,
            Capabilities = _options.Capabilities,
            ProtocolVersion = _options.ClientProtocolVersion,
            CapabilityDeclarations = _options.CapabilityDeclarations,
            Domains = _options.Domains,
        };

        return await CallAsync<RegistrationResult>(transport, Methods.RegisterApplication, registration, ct);
    }

    private JsonObject TokenParams() => new() { ["token"] = _token };

    private JsonObject TokenParams(object values)
    {
        var obj = JsonDefaults.ToObject(values)!;
        obj["token"] = _token;
        return obj;
    }

    private async Task<T> CallAsync<T>(string method, object? parameters, CancellationToken ct) =>
        await CallAsync<T>(_transport, method, parameters, ct);

    private async Task<T> CallAsync<T>(PipeTransport transport, string method, object? parameters, CancellationToken ct)
    {
        await _callGate.WaitAsync(ct);
        try
        {
            var result = await transport.CallAsync(method, JsonDefaults.ToObject(parameters), ct);
            if (typeof(T) == typeof(JsonNode) || typeof(T) == typeof(JsonObject))
            {
                return (T)(object)result!;
            }

            if (result is null)
            {
                return default!;
            }

            return result.Deserialize<T>(JsonDefaults.Wire)!;
        }
        finally
        {
            _callGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _transport.DisposeAsync();
        if (_eventTransport is not null)
        {
            await _eventTransport.DisposeAsync();
        }

        _callGate.Dispose();
    }
}
```


## 6. `tests/Integration/SessionLifecycleTests.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：119 ／ sha256(前12)：`abd1f419987d`

```csharp
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 连接与会话生命周期：连接关闭必须回收令牌，事件订阅必须注册在自己的连接上。
/// 这两点此前都不成立——注册表只增不减，订阅还会在主管道上多注册一个孤儿会话。
/// 断言按"本测试自己的令牌/应用 ID"取值，不依赖全局会话计数（其他测试的回收是异步的）。
/// </summary>
[Collection("Integration")]
public class SessionLifecycleTests
{
    private readonly IntegrationHostFixture _fixture;

    public SessionLifecycleTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId) => new()
    {
        ApplicationId = appId,
        DisplayName = appId,
        Version = "1.0.0",
        Kind = ApplicationKind.ThirdParty,
        Capabilities = [Capability.Search, Capability.Resolve],
        CapabilityDeclarations = [new CapabilityDeclaration { Name = CapabilityNames.PublishEvent }],
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    private int SessionsOf(string applicationId) =>
        _fixture.Host.Registry.ActiveSessions.Count(s => s.ApplicationId == applicationId);

    [Fact]
    public async Task Connect_Disconnect_Removes_Token()
    {
        var appId = $"test.leak-{Guid.CreateVersion7():N}";
        var registry = _fixture.Host.Registry;

        var client = new PlatformClient(Options(appId));
        await client.ConnectAsync();

        var token = client.Token;
        Assert.False(string.IsNullOrEmpty(token));
        Assert.NotNull(registry.GetSession(token));
        Assert.Equal(1, SessionsOf(appId));

        await client.DisposeAsync();

        // 连接关闭由 Host 的读循环感知，需要给一点时间
        await WaitUntilAsync(() => registry.GetSession(token) is null, TimeSpan.FromSeconds(5));
        Assert.Null(registry.GetSession(token));
        Assert.Equal(0, SessionsOf(appId));
    }

    [Fact]
    public async Task Subscribe_Uses_Event_Connection_And_Leaves_No_Orphan_Session()
    {
        var appId = $"test.sub-{Guid.CreateVersion7():N}";
        var probeName = $"session.lifecycle.probe-{Guid.CreateVersion7():N}";
        var received = new TaskCompletionSource<EventEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);

        var client = new PlatformClient(Options(appId));
        try
        {
            await client.ConnectAsync();
            Assert.Equal(1, SessionsOf(appId));

            // 共享 Host 上还有别的事件在流，只认自己发的那条
            await client.SubscribeEventsAsync(envelope =>
            {
                if (envelope.EventName == probeName)
                {
                    received.TrySetResult(envelope);
                }

                return Task.CompletedTask;
            });

            // 主连接 + 事件连接各一份会话；修复前会在主管道上再多注册一份孤儿会话（共 3 份）
            Assert.Equal(2, SessionsOf(appId));

            await client.PublishDomainEventAsync(new DomainEventPublishRequest
            {
                Domain = "test",
                EventName = probeName,
                Payload = new System.Text.Json.Nodes.JsonObject { ["probe"] = true },
            });

            var delivered = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(received.Task, delivered);
            Assert.Equal(probeName, received.Task.Result.EventName);
        }
        finally
        {
            await client.DisposeAsync();
        }

        // 两份会话都必须回收；孤儿会话会永远留着
        await WaitUntilAsync(() => SessionsOf(appId) == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, SessionsOf(appId));
    }
}
```


## 7. `tests/Integration/MethodRegistryTests.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：145 ／ sha256(前12)：`898c15ad33f8`

```csharp
using System.Reflection;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Protocol;
using WEN.Audio.SDK;
using WEN.Audio.Security;

namespace Integration;

/// <summary>
/// 方法登记一致性：GetPlatformInfo().SupportedMethods 必须与 Methods 常量一一对应，
/// 且每个被声明的方法都真的在 Host 的分发 switch 里有分支。
/// 这类漂移很隐蔽——能力协商看起来正常，实际调用才发现"声明了但没实现"。
/// </summary>
[Collection("Integration")]
public class MethodRegistryTests
{
    private readonly IntegrationHostFixture _fixture;

    public MethodRegistryTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>Methods 类中全部方法常量（按字符串值去重前的原始值）。</summary>
    private static IReadOnlyList<string> AllMethodConstants() =>
        typeof(Methods)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

    [Fact]
    public void Method_Constants_Have_No_Duplicates()
    {
        var names = AllMethodConstants();
        Assert.NotEmpty(names);

        var duplicates = names
            .GroupBy(n => n, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(duplicates.Count == 0,
            $"Methods has duplicate name values: {string.Join(", ", duplicates)}");
    }

    [Fact]
    public async Task SupportedMethods_Matches_Method_Constants()
    {
        await using var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = $"test.methods-{Guid.CreateVersion7():N}",
            DisplayName = "Method Registry Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = [Capability.Search],
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        var declared = AllMethodConstants().Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal);
        var supported = info.SupportedMethods.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal);

        Assert.Equal(declared, supported);
    }

    [Fact]
    public async Task Every_Method_With_Requirements_Is_Declared()
    {
        await using var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = $"test.reqs-{Guid.CreateVersion7():N}",
            DisplayName = "Requirement Registry Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = [Capability.Search],
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        var supported = info.SupportedMethods.ToHashSet(StringComparer.Ordinal);

        // 授权表里写了要求、却没登记为支持的方法：说明要么删表项，要么补方法
        var orphans = AuthorizationService.MethodsWithRequirements
            .Where(m => !supported.Contains(m))
            .ToList();

        Assert.True(orphans.Count == 0,
            $"Authorization requirements reference undeclared methods: {string.Join(", ", orphans)}");
    }

    [Fact]
    public async Task Every_Declared_Method_Is_Handled_By_Host()
    {
        await using var raw = new PipeTransport(PipeNames.V1);
        await raw.ConnectAsync(null, false, 3000);

        var registration = new ApplicationRegistration
        {
            ApplicationId = $"test.wiring-{Guid.CreateVersion7():N}",
            DisplayName = "Wiring Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = Enum.GetValues<Capability>(),
            CapabilityDeclarations =
            [
                new CapabilityDeclaration { Name = CapabilityNames.PublishEvent },
                new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
                new CapabilityDeclaration { Name = CapabilityNames.TaskExecutor },
            ],
        };

        var registered = await raw.CallAsync(
            Methods.RegisterApplication, JsonDefaults.ToObject(registration), CancellationToken.None);
        var token = registered?["token"]?.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(token));

        var unwired = new List<string>();
        foreach (var method in AllMethodConstants().Distinct(StringComparer.Ordinal))
        {
            var parameters = new JsonObject { ["token"] = token };
            try
            {
                await raw.CallAsync(method, parameters, CancellationToken.None);
            }
            catch (PlatformCallException ex) when (ex.Code == ErrorCodes.MethodNotFound)
            {
                unwired.Add(method);
            }
            catch (PlatformCallException)
            {
                // 参数不全/无权限/找不到对象都属正常：说明方法确实被处理了
            }
        }

        Assert.True(unwired.Count == 0,
            $"Declared in SupportedMethods but not dispatched by Host: {string.Join(", ", unwired)}");
    }
}
```


## 8. `docs/Spec/api-reference.md`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：198 ／ sha256(前12)：`9a2cdf38703d`

```markdown
# WEN Audio Platform 1.2 — API 参考

> 版本：1.2.0 ｜ 协议：1.2（最低客户端 1.0）｜ 传输：Named Pipe + JSON-RPC 2.0（帧=单行 JSON + `\n`，上限 16MiB）
> 方法名常量：`src/WEN.Audio.Contracts/JsonRpcModel.cs` → `Methods`（33 个 Host 方法 + 1 个通知）
> 能力授权表：`src/WEN.Audio.Security/Security.cs` → `AuthorizationService`（枚举能力 + 字符串声明按“或”合并）
> 通用接口：`docs/Spec/universal-interface.md`；决策：`docs/ADR/ADR-011-universal-domain-interface.md`

## 0. 通用约定

- 调用前必须 `RegisterApplication`；缺令牌或令牌无效 → `TOKEN_INVALID(-32002)`
  （注：`UNAUTHORIZED(-32001)` 保留给"有令牌但身份不被接受"的场景，当前无路径返回它）。
- 所有时间 ISO-8601 UTC；所有枚举字符串；null 字段省略（见《数据模型规范》§3）。
- 通知：Host → 客户端 `PlatformEvent`（params = 完整 EventEnvelope）。
- 幂等键：所有写方法接受可选 `idempotencyKey`，同键同参返回首次结果；领域事件同键返回原事件。
- 1.x 为增量协议：1.0 客户端仍可连接（`MinClientProtocolVersion = "1.0"`）；新方法/字段必须先探测
  （`SupportsMethod` / `SupportsFeature`）。

## 1. 连接与发现（6）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `Ping` | — | `{ pong, serverTime }` | 无 |
| `RegisterApplication` | `applicationId, displayName, version, kind, capabilities[], protocolVersion?, domains[]?, capabilityDeclarations[]?` | `{ token, protocolVersion, serverTime }` | 无 |
| `GetPlatformInfo` | — | `{ protocolVersion, contractVersion, hostVersion, minClientProtocolVersion, supportedMethods[], protocolFeatures[], serverTime }` | 无 |
| `CheckCompatibility` | `clientProtocolVersion` | `{ compatible, protocolVersion, minClientProtocolVersion, reason? }` | 无 |
| `GetApplicationCapabilities` | — | `ApplicationCapabilities[]`（含域、能力声明、协议版本） | 无 |
| `ListApplications` | — | `ApplicationCapabilities[]`（v1.1 应用发现别名） | 无 |

**兼容规则**（CheckCompatibility）：主版本相同 且 客户端 ≥ `minClientProtocolVersion` → 兼容。
（例：服务端 1.2/最低 1.0：客户端 1.0/1.1/1.2 兼容；0.9/2.0 不兼容。）

`ProtocolFeatures` 当前包括（8 项）：`application-domains`、`capability-declarations`、
`object-references`、`domain-events`、`domain-tasks`、`audio-bus`、
`file-identity`（1.2）、`delivery-tracking`（1.2）。

## 2. 通用域（1.1）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `PublishDomainEvent` | `DomainEventPublishRequest` | `EventEnvelope`（`eventType=DomainEvent`） | `platform.event.publish` 声明 |

`DomainEventPublishRequest`：
`domain, eventName, subject?, objects[], payload, correlationId?, causationId?, taskId?, idempotencyKey?`。

- `subject` / `objects` 使用 `PlatformObjectRef { domain, type, id, applicationId?, displayName?, metadata? }`。
- 不要求 `assetId`；Audio Bus 的设备/会话/路由/快照使用 `domain="wen.audio.bus"`。
- 同一应用内同一 `idempotencyKey` 重复发布返回原 `eventId` / `sequence`，不重复追加，也不重复推送；
  幂等键按应用隔离。

## 3. 资产域（10）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetAsset` | `assetId` | Asset / null | Search |
| `ResolveAsset` | `assetId` | `AssetLocationResolveResult`（身份→当前位置） | Search / Resolve |
| `SearchAssets` | `AssetSearchQuery` | `PagedResult<Asset>` | Search |
| `GetAssetLocation` | `assetId` | `AssetLocationResolveResult`（`assetId, state, contentId?, locations[], primaryPath?`） | Search |
| `GetAssetRelationships` | `assetId` | `AssetRelationship[]` | Search |
| `CreateAsset` | `AssetDraft` | Asset（发 AssetCreated） | AssetManagement |
| `UpdateMetadata` | `assetId, metadata?, user?, idempotencyKey?` | Asset（发 AssetMetadataChanged） | Tag |
| `CreateAssetVersion` | `assetId, reason, newContentHash?, processingParameters?, processingTool?, sourceAssetId?, operationId?, taskId?` | Asset（发 AssetVersionCreated） | AssetManagement |
| `PublishAsset` | `path, sourceAssetId, contentHash?, displayName?, tool?, parameters?, taskId?` | Asset（插件/DAW 发布产物，宪法 1.4） | Publish |
| `UpdateAssetLocation` | `assetId, newPath, oldPath?, operationId?` | Asset（发 AssetMoved，**Asset ID 不变**） | Move / Rename |

> 资产域是 `wen.audio.asset` 的既有实现；1.1 不改变 Asset ID / Content ID / 资产事件语义。

## 3b. 公共文件身份（1.2 / ADR-012）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `BindAssetFile` | `assetId, path, contentHash?, fileSize?` | `AssetFileRecord`（幂等） | AssetManagement / Organize / Scan |
| `MoveAssetFile` | `fileId, newPath, isRename?, operationId?, contentHash?, fileSize?` | `AssetFileRecord`（发 AssetRenamed 或 AssetMoved） | Rename / Move / Organize / AssetManagement |
| `ListAssetFiles` | `assetId, includeHistory?`（默认 true） | `AssetFileRecord[]` | Search / Resolve / AssetManagement / Scan / Organize |
| `GetAssetFileByPath` | `path` | `{ found, file? }` | Search / Resolve / AssetManagement / Scan / Organize |

`AssetFileRecord`：`fileId, assetId, locationId, path, state, contentHash?, fileSize?, createdAt, updatedAt`。

规则：

- `BindAssetFile` 幂等：同一 (资产, 路径) 返回同一 `fileId` / `locationId`。
- 路径已属于**另一个资产** → `ASSET_FILE_PATH_CONFLICT`，不静默改绑。
- `MoveAssetFile` 保持 `fileId` 不变，产生新 `locationId`，旧行转 `state=Superseded`（历史可查）。
- `MoveAssetFile` 的 `isRename` 省略时由 Platform 判定（规范化后比较新旧目录是否相同）；
  显式传值则以调用方为准。事件类型据此选择 `AssetRenamed` 或 `AssetMoved`。
  同理 `UpdateAssetLocation` 也按目录是否变化自动选择事件类型，不依赖调用方声明。
- 路径必须为绝对路径；相对路径 → `INVALID_PARAMS`。
- 一个资产可有多个文件（多副本），因此 `assetId` 不唯一。

## 3c. 本机能力说明书（1.3 / ADR-015）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `DiscoverTools` | `kinds?, deep?, allowProcessProbe?, extraRoots?, rootsOnly?` | `DiscoverySummary` | `platform.capability.discover` |
| `ListTools` | `kinds?, states?, minLevel?, maxRisk?, text?, limit?, offset?` | `ToolRecord[]` | `platform.capability.read` |
| `GetTool` | `toolId` | `ToolRecord` | `platform.capability.read` |
| `VerifyTools` | `toolIds?`（空=全部）, `allowProcessProbe?` | `ToolVerificationResult[]` | `platform.capability.verify` |
| `GetToolCatalog` | 同 `ListTools` 的筛选参数 | `ToolCatalogDocument` | `platform.capability.read` |

`DiscoverySummary`：`runId, startedAt, completedAt, totalFound, added, updated, unchanged, missing,
byKind, errors[], elapsedMilliseconds`。

`ToolVerificationResult`：`toolId, name, previousLevel, level, state, note, changed`。

`ToolCatalogDocument`：`schemaVersion, generatedAt, hostVersion, protocolVersion, machineName,
toolCount, tools[], statistics{}, caveats[]`。

规则：

- `rootsOnly=true` 时**只扫 `extraRoots`**，不读注册表、不扫标准安装位置——用于定向扫描与可重复验收。
- `allowProcessProbe` 默认 `false`。为 `true` 时才会执行 `--version` 探测，且有 3 秒超时、
  杀进程树、不走 shell、**跳过 GUI 程序**四道约束。
- `missing` 只针对本轮真正扫过的 `kinds` 计算；只扫 VST3 不会把已装软件标成消失。
- `VerifyTools` 只复核位置与证据，等级**只会保持或下降**；唯一例外是 CLI 重新探测成功拿到新证据。
- 未知 `toolId` → `TOOL_NOT_FOUND(-32080)`。
- `caveats` 是返回值的正式组成部分：它说明本份文档"不知道什么"，下游不得忽略。

## 3d. 扫描历史 / 音源库 / 插件探测（1.4 / ADR-016）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `GetScanHistory` | `limit?`（默认 10）, `runId?` | `ScanRunInfo[]`；给 `runId` 时含 `changes[]` | `platform.capability.read` |
| `ListLibraryRoots` | — | `LibraryRoot[]` | `platform.capability.read` |
| `AddLibraryRoot` | `path`, `label?` | `LibraryRoot` | `platform.capability.configure` |
| `RemoveLibraryRoot` | `path` | `{ removed, path }` | `platform.capability.configure` |
| `ReportPluginProbe` | `toolId?`/`cid?`, `load`, `parametersReadable?`, `parametersWritable?`, `audioProcessed?`, `automationVerified?`, `notes?` | `PluginProbeApplyResult` | `platform.capability.verify` |

`ScanRunInfo`：`runId, startedAt, completedAt, totalFound, added, updated, unchanged, missing, moved,
incremental, skippedScopes[], elapsedMilliseconds, changes[]`。

`LibraryRoot`：`path, label?, source(user|auto), addedAt, isAvailable, discoveredCount`。

`PluginProbeApplyResult`：`matched, toolId?, previousLevel, level, raisedCapabilities[], note`。

规则：

- `DiscoverTools.incremental`（默认 `true`）：作用域签名不变则跳过，并复用库里记录计入 `unchanged`。
  设 `false` 强制全量。
- `missing` 只针对本轮真正扫过的类型；被跳过的类型不参与判定。
- `AddLibraryRoot` 立即校验目录存在，不存在返回 `LIBRARY_ROOT_UNAVAILABLE(-32084)`。
- `RemoveLibraryRoot` 只删配置，**不动磁盘上的任何文件**；未登记返回 `LIBRARY_ROOT_NOT_FOUND(-32083)`。
- `ReportPluginProbe` 的 `reportedBy` **由 Host 从会话注入**，请求里没有这个字段。
  匹配不到插件时 `matched=false`，但原始上报仍会入库（可能插件还没扫描）。
- 等级提升严格按"实测到的那一级"：`load=Loaded` 只抬 `host-load`，不会连带抬 `process-audio`。

## 4. 事件域（3）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `SubscribeEvents` | `fromSequence?`（重连补拉起点） | 确认 + 后续 `PlatformEvent` 推送 | 无（注册即可） |
| `AcknowledgeEvent` | `sequence` | 推进本应用游标 | 无 |
| `PublishDomainEvent` | 见 §2 | `EventEnvelope` | `platform.event.publish` |

订阅走**独立连接**（SDK 自动管理）：推送与请求/响应分离，ACK 走控制连接。
断线重连：SDK 以本地已 ACK 游标为 `fromSequence` 自动补拉，**至少一次**。
1.0 客户端会收到 1.1 事件但可安全忽略未知字段；1.1 客户端应同时处理强类型事件与 `DomainEvent`。

## 5. 任务域（8）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `CreateTask` | `TaskCreateRequest`（支持 `type=DomainTask`、`domain`、`taskName`、`inputObjects[]`） | TaskRecord | Organize / AssetManagement 或 `platform.task.initiate` |
| `AcceptTask` | `taskId` | TaskRecord | 目标应用 |
| `UpdateTaskStatus` | `taskId, status, waitingReason?` | TaskRecord | 目标应用 |
| `FailTask` | `taskId, error` | TaskRecord（幂等） | **仅执行方** |
| `CompleteTask` | `taskId, result, idempotencyKey` | TaskRecord（幂等） | **仅执行方** |
| `GetTaskResult` | `taskId` | TaskRecord / null | **仅参与方**（发起方或执行方） |
| `ListPendingTasks` | — | TaskRecord[]（目标是本应用的待接手任务） | 无（注册即可） |
| `CancelTask` | `taskId, reason?` | TaskRecord（幂等） | **发起方或执行方** |

> 资产任务继续使用 `inputAssets/outputAssets/changes`；通用任务使用
> `inputObjects/outputObjects/objectChanges`。两者可并存，但 DomainTask 不要求 Asset ID。
> 授权规则（ADR-014）：任务状态只能由参与方改动。发起方与执行方都可 `CancelTask`；
> `FailTask` 仅执行方（发起方想放弃请用 Cancel）；非参与方一律 `TASK_NOT_AUTHORIZED(-32024)`，
> 目标不匹配时 `TASK_NOT_TARGETED_AT_YOU(-32022)`。无 Host 特权绕过。

## 6. 操作域（1）

| 方法 | 参数 | 返回 | 所需能力 |
|------|------|------|----------|
| `ReportOperation` | `operationId, type, status, details?, assetIds?` | 完成回执 | Scan/Organize/Move/Rename/Delete/Restore（按 type） |

操作生命周期：`ReportOperationStartedAsync`（返回 operationId）→ 执行 →
`ReportOperation`/`CompleteOperationAsync(status=Completed/Failed/Aborted, details?)`
→ 对应 OperationStarted/Completed/Failed 事件。`batchId` 用于跨系统对账（Cleaner Operations.BatchId）。

## 7. 错误返回

所有错误见《错误码规范》。令牌缺失/无效 → `-32002 TOKEN_INVALID`；
越能力调用 → `-32003 CAPABILITY_DENIED`；越权改任务 → `-32024 TASK_NOT_AUTHORIZED`；
路径已绑定其他资产 → `-32071 ASSET_FILE_PATH_CONFLICT`；领域事件因果环 → `-32060 EVENT_LOOP_DETECTED`。

## 8. SDK 对照（C#）

`src/WEN.Audio.SDK/PlatformClient.cs` 提供对应强类型方法：
连接注册、应用发现、资产 API、`PublishDomainEventAsync`、`CreateDomainTaskAsync`、
事件订阅独立连接、自动补拉，以及 `SupportsMethod` / `SupportsFeature` / `InvokeAsync<T>` 版本探测逃生舱。

第三方语言接入见 `handoff/ThirdParty_Integration_Guide.md`（JSON-RPC over Named Pipe 可直接实现）。
```


---

# B. Audio Bus 仓库（闭环 2 用）


## 9. `src/WenAudioBus/Integration/PlatformContract.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：273 ／ sha256(前12)：`56f59b0a479c`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WenAudioBus.Integration;

/// <summary>
/// A verbatim mirror of the parts of the WEN Audio Platform 1.0 public contract
/// that WEN Audio Bus is permitted to use.
/// </summary>
/// <remarks>
/// <para>
/// WEN Audio Bus takes no build or runtime dependency on the Platform assemblies:
/// it has to start, control audio and persist its own settings with no Platform
/// present at all (Product Constitution §9.3, §9.5; docs/V1/v1-scope.md §6.2).
/// The wire contract is therefore mirrored here rather than referenced.
/// </para>
/// <para>
/// Nothing in this file is invented. Every constant is copied from the frozen
/// Platform source and is re-checked against that source by the acceptance
/// harness (tools/WenBusVerify, Stage6Checks) on every run:
/// </para>
/// <list type="bullet">
///   <item><description>pipe name and frame limit — <c>src/WEN.Audio.Protocol/PipeConnection.cs</c>, <c>Framing.cs</c></description></item>
///   <item><description>method names and error codes — <c>src/WEN.Audio.Contracts/JsonRpcModel.cs</c></description></item>
///   <item><description>connection states — <c>src/WEN.Audio.Contracts/Enums.cs</c></description></item>
///   <item><description>payload shapes — <c>src/WEN.Audio.Contracts/PlatformModel.cs</c></description></item>
/// </list>
/// <para>
/// The method set is deliberately a subset of the 26 frozen methods: exactly the
/// five that require no asset capability. WEN Audio Bus owns no audio assets
/// (Product Constitution §9.2), so the asset, task and operation methods are out
/// of scope by contract — not by omission.
/// </para>
/// </remarks>
internal static class PlatformWire
{
    /// <summary>Platform <c>PipeNames.V1</c> — the only pipe the frozen protocol listens on.</summary>
    public const string PipeName = "WEN.Audio.Platform.v1";

    /// <summary>Platform <c>Framing.MaxFrameBytes</c> — one UTF-8 JSON line plus '\n'.</summary>
    public const int MaxFrameBytes = 16 * 1024 * 1024;

    /// <summary>Platform <c>SdkOptions.ClientProtocolVersion</c> default.</summary>
    public const string ClientProtocolVersion = "1.0";

    /// <summary>
    /// The five frozen method names this client may call, copied from
    /// <c>Methods</c> in JsonRpcModel.cs. All five are anonymous or
    /// token-only; none is capability-gated.
    /// </summary>
    public static class Methods
    {
        public const string Ping = "Ping";
        public const string RegisterApplication = "RegisterApplication";
        public const string GetPlatformInfo = "GetPlatformInfo";
        public const string CheckCompatibility = "CheckCompatibility";
        public const string GetApplicationCapabilities = "GetApplicationCapabilities";

        /// <summary>Every method the adapter is allowed to put on the wire.</summary>
        public static readonly string[] Allowed =
        [
            Ping,
            RegisterApplication,
            GetPlatformInfo,
            CheckCompatibility,
            GetApplicationCapabilities,
        ];
    }

    /// <summary>
    /// Error codes copied from <c>ErrorCodes</c> in JsonRpcModel.cs. Only the
    /// codes a connecting client can actually receive are mirrored.
    /// </summary>
    public static class ErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int Unauthorized = -32001;
        public const int TokenInvalid = -32002;
        public const int CapabilityDenied = -32003;
        public const int VersionIncompatible = -32040;
        public const int MigrationInProgress = -32041;
        public const int StorageUnavailable = -32042;
        public const int RateLimited = -32050;
    }

    /// <summary>
    /// Codes that mean "try again later" rather than "you asked for something
    /// wrong" — the distinction the adapter's failure semantics rest on.
    /// </summary>
    public static bool IsTransient(int code) => code is
        ErrorCodes.InternalError or
        ErrorCodes.MigrationInProgress or
        ErrorCodes.StorageUnavailable or
        ErrorCodes.RateLimited;
}

/// <summary>
/// Platform <c>ConnectionState</c> (Enums.cs), mirrored. Names and numeric
/// values match the contract so a report can compare them directly.
/// </summary>
internal enum PlatformConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Unavailable = 4,
}

/// <summary>Platform <c>ApplicationRegistration</c> (PlatformModel.cs) — the only request body we send.</summary>
internal sealed record PlatformRegistrationRequest
{
    public required string ApplicationId { get; init; }

    public required string DisplayName { get; init; }

    public required string Version { get; init; }

    /// <summary>String on the wire (Platform serialises enums as strings).</summary>
    public required string Kind { get; init; }

    public required IReadOnlyList<string> Capabilities { get; init; }
}

/// <summary>Platform <c>PlatformInfo</c> (PlatformModel.cs).</summary>
internal sealed record PlatformInfoDto
{
    public string? ProtocolVersion { get; init; }

    public string? ContractVersion { get; init; }

    public string? HostVersion { get; init; }

    public string? MinClientProtocolVersion { get; init; }

    public DateTimeOffset? ServerTime { get; init; }

    public int ConnectedApplications { get; init; }

    public IReadOnlyList<string> SupportedMethods { get; init; } = [];

    public string? DataDirectory { get; init; }
}

/// <summary>Platform <c>RegistrationResult</c> (PlatformModel.cs): <c>{ token, platform }</c>.</summary>
internal sealed record PlatformRegistrationResult
{
    public string? Token { get; init; }

    public PlatformInfoDto? Platform { get; init; }
}

/// <summary>Platform <c>CompatibilityResult</c> (PlatformModel.cs).</summary>
internal sealed record PlatformCompatibilityResult
{
    public bool Compatible { get; init; }

    public string? Reason { get; init; }

    public string? ProtocolVersion { get; init; }

    public string? MinClientProtocolVersion { get; init; }
}

/// <summary>Platform <c>ApplicationCapabilities</c> (PlatformModel.cs).</summary>
internal sealed record PlatformApplicationCapabilities
{
    public string? ApplicationId { get; init; }

    public string? DisplayName { get; init; }

    public string? Kind { get; init; }

    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public string? Version { get; init; }
}

/// <summary>
/// One JSON-RPC 2.0 envelope, used for both directions. Mirrors the field names
/// of <c>JsonRpcRequest</c>/<c>JsonRpcResponse</c> (JsonRpcModel.cs).
/// </summary>
internal sealed record PlatformRpcEnvelope
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    /// <summary>
    /// A JSON-RPC id: number or string, as the contract allows. Left as a node
    /// because the adapter only ever matches its own ids back.
    /// </summary>
    [JsonPropertyName("id")]
    public JsonNode? Id { get; init; }

    [JsonPropertyName("method")]
    public string? Method { get; init; }

    [JsonPropertyName("params")]
    public JsonObject? Params { get; init; }

    [JsonPropertyName("result")]
    public JsonNode? Result { get; init; }

    [JsonPropertyName("error")]
    public PlatformRpcError? Error { get; init; }
}

/// <summary>Platform <c>JsonRpcErrorBody</c> (JsonRpcModel.cs).</summary>
internal sealed record PlatformRpcError
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

/// <summary>
/// Serialiser options mirroring <c>JsonDefaults.Wire</c> (JsonRpcModel.cs):
/// camelCase, enums as strings, null omitted. Mirrored, not referenced.
/// </summary>
internal static class PlatformJson
{
    public static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// WEN Audio Bus's own identity on the Platform.
/// </summary>
/// <remarks>
/// <para>
/// This is an <b>application</b> identity, not an asset identity. WEN Audio Bus
/// controls running Windows audio sessions; it owns no audio assets. The two
/// identity systems are orthogonal and must never be mapped onto each other
/// (Product Constitution §9.2; docs/V1/v1-scope.md N-13).
/// </para>
/// <para>
/// The declared capability set is <b>empty, deliberately</b>. Every value of the
/// Platform <c>Capability</c> enum (Scan, Organize, Move, Rename, Restore, Hash,
/// Search, Preview, Tag, Publish, AssetManagement, Resolve, ImportPlace,
/// TimelineRead, TimelineWrite) names an audio-<i>asset</i> operation. WEN Audio
/// Bus performs none of them, so the honest declaration is an empty set rather
/// than a plausible-looking one.
/// </para>
/// </remarks>
internal static class PlatformIdentity
{
    /// <summary>Stable application id, in the contract's <c>wen.*</c> form.</summary>
    public const string ApplicationId = "wen.audio-bus";

    public const string DisplayName = "WEN Audio Bus";

    /// <summary>
    /// Platform <c>ApplicationKind.Tool</c> (= 6). WEN Audio Bus is a resident
    /// system-tray utility; it is not a Cleaner, a Library, a DAW, a plugin or a
    /// video editor, and it is not a third-party application.
    /// </summary>
    public const string Kind = "Tool";

    /// <summary>See the type remarks: empty is the correct declaration.</summary>
    public static IReadOnlyList<string> Capabilities => [];
}
```


## 10. `src/WenAudioBus/Integration/PlatformAdapter.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：355 ／ sha256(前12)：`ffbf4f1968c7`

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WenAudioBus.Core;

namespace WenAudioBus.Integration;

/// <summary>
/// The WEN Audio Platform integration boundary for WEN Audio Bus
/// (docs/V1/v1-scope.md §6.1, B-01 … B-09).
/// </summary>
/// <remarks>
/// <para>
/// This is the only type in the product that knows the Platform exists. No Core
/// Audio code, no view model and no setting references it; the composition root
/// constructs it once and forgets about it. There is no interface, no container
/// and no event bus here on purpose (Product Constitution §9.5): a concrete
/// class with a state field is the whole boundary.
/// </para>
/// <para>
/// <b>Independence is structural, not promised.</b> <see cref="ConnectAsync"/>
/// never throws, never retries, never starts a host process and never blocks the
/// caller's thread. When there is no Platform — the normal case for V1 — it
/// settles into <see cref="PlatformConnectionState.Unavailable"/> and stops.
/// Everything the Bus actually does (tray, panels, per-app volume, per-app mute,
/// master volume, local snapshot) is untouched by any of it.
/// </para>
/// <para>
/// <b>What the Bus may call is fixed by contract.</b> Every method name goes
/// through <see cref="PlatformWire.Methods.Allowed"/>; anything else is refused
/// before a frame is written. WEN Audio Bus has no asset capability to declare,
/// so the asset, task and operation families are out of scope — see
/// <see cref="PlatformIdentity"/>.
/// </para>
/// </remarks>
internal sealed class PlatformAdapter : IDisposable
{
    private readonly int _connectTimeoutMs;
    private readonly int _callTimeoutMs;

    private PlatformConnection? _connection;
    private bool _disposed;

    public PlatformAdapter(string? pipeName = null, int connectTimeoutMs = 1500, int callTimeoutMs = 3000)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName) ? PlatformWire.PipeName : pipeName;
        _connectTimeoutMs = connectTimeoutMs;
        _callTimeoutMs = callTimeoutMs;
    }

    /// <summary>Pipe this adapter talks to. The real host uses <see cref="PlatformWire.PipeName"/>.</summary>
    public string PipeName { get; }

    public PlatformConnectionState State { get; private set; } = PlatformConnectionState.Disconnected;

    /// <summary>Human-readable reason for the current non-connected state; null while connected.</summary>
    public string? LastError { get; private set; }

    /// <summary>Platform error code behind <see cref="LastError"/>, when the Platform supplied one.</summary>
    public int? LastErrorCode { get; private set; }

    public PlatformInfoDto? PlatformInfo { get; private set; }

    /// <summary>What the Platform reports about this application, straight from the host.</summary>
    public IReadOnlyList<PlatformApplicationCapabilities> PlatformCapabilities { get; private set; } = [];

    /// <summary>This application's own row in <see cref="PlatformCapabilities"/>, if the host echoed it.</summary>
    public PlatformApplicationCapabilities? OwnCapabilities =>
        PlatformCapabilities.FirstOrDefault(c =>
            string.Equals(c.ApplicationId, PlatformIdentity.ApplicationId, StringComparison.Ordinal));

    /// <summary>How many times a connect has been attempted. Expected to be exactly 1 in V1.</summary>
    public int ConnectAttempts { get; private set; }

    /// <summary>Handshake steps that actually completed on the last successful connect (0 … 3).</summary>
    public int HandshakeSteps { get; private set; }

    /// <summary>Frames actually exchanged on the current connection. Zero unless a host answered.</summary>
    public int FramesWritten => _connection?.FramesWritten ?? 0;

    public int FramesRead => _connection?.FramesRead ?? 0;

    public bool IsConnected => State == PlatformConnectionState.Connected;

    /// <summary>
    /// Performs the whole handshake: connect, register, check compatibility,
    /// confirm the declared identity. Returns true only when all of it worked.
    /// </summary>
    /// <remarks>
    /// Bounded by construction — one connect attempt, one call timeout each, no
    /// retry and no background loop afterwards. Safe to discard the returned task.
    /// </remarks>
    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (_disposed || State == PlatformConnectionState.Connecting)
        {
            return false;
        }

        ConnectAttempts++;
        LastError = null;
        LastErrorCode = null;
        State = PlatformConnectionState.Connecting;

        var connection = new PlatformConnection(PipeName);
        connection.Lost += OnConnectionLost;

        var openError = await connection.OpenAsync(_connectTimeoutMs, ct).ConfigureAwait(false);
        if (openError is not null)
        {
            connection.Lost -= OnConnectionLost;
            connection.Dispose();
            Fail(null, openError);
            return false;
        }

        _connection = connection;
        HandshakeSteps = 0;

        // Step 1 — register. The identity we present is the Bus's own application
        // identity; no asset identity is involved or invented.
        var registration = new PlatformRegistrationRequest
        {
            ApplicationId = PlatformIdentity.ApplicationId,
            DisplayName = PlatformIdentity.DisplayName,
            Version = ProductInfo.Version,
            Kind = PlatformIdentity.Kind,
            Capabilities = PlatformIdentity.Capabilities,
        };

        var registered = await CallAsync(PlatformWire.Methods.RegisterApplication, ToParams(registration), ct)
            .ConfigureAwait(false);
        if (!registered.IsSuccess)
        {
            return Abandon(registered.Code, registered.Message);
        }

        var result = Deserialize<PlatformRegistrationResult>(registered.Result);
        if (string.IsNullOrEmpty(result?.Token))
        {
            return Abandon(PlatformWire.ErrorCodes.InvalidParams, "registration returned no token");
        }

        PlatformInfo = result.Platform;
        HandshakeSteps = 1;

        // Step 2 — compatibility. A host we cannot speak to is worse than no host.
        var compatibility = await CallAsync(
                PlatformWire.Methods.CheckCompatibility,
                new JsonObject { ["clientProtocolVersion"] = PlatformWire.ClientProtocolVersion },
                ct)
            .ConfigureAwait(false);
        if (!compatibility.IsSuccess)
        {
            return Abandon(compatibility.Code, compatibility.Message);
        }

        var compatible = Deserialize<PlatformCompatibilityResult>(compatibility.Result);
        if (compatible is null || !compatible.Compatible)
        {
            return Abandon(
                PlatformWire.ErrorCodes.VersionIncompatible,
                compatible?.Reason ?? "the host reported the client protocol version as incompatible");
        }

        HandshakeSteps = 2;

        // Step 3 — ask the host what it thinks we are. This is the check that the
        // declared identity was actually accepted rather than merely sent.
        var capabilities = await CallAsync(
                PlatformWire.Methods.GetApplicationCapabilities,
                TokenParams(result.Token),
                ct)
            .ConfigureAwait(false);
        if (!capabilities.IsSuccess)
        {
            return Abandon(capabilities.Code, capabilities.Message);
        }

        PlatformCapabilities = DeserializeList<PlatformApplicationCapabilities>(capabilities.Result);
        HandshakeSteps = 3;

        State = PlatformConnectionState.Connected;
        LastError = null;
        LastErrorCode = null;
        return true;
    }

    /// <summary>
    /// A real ongoing call, used to show the boundary is not merely a handshake.
    /// Returns the reply as data; a failure never becomes an exception.
    /// </summary>
    public async Task<PlatformReply> TryGetPlatformInfoAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        var reply = await CallAsync(PlatformWire.Methods.GetPlatformInfo, null, ct).ConfigureAwait(false);
        if (reply.IsSuccess)
        {
            var info = Deserialize<PlatformInfoDto>(reply.Result);
            if (info is not null)
            {
                PlatformInfo = info;
            }
        }

        return reply;
    }

    /// <summary>A plain liveness call on the anonymous surface.</summary>
    public async Task<PlatformReply> TryPingAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        return await CallAsync(PlatformWire.Methods.Ping, null, ct).ConfigureAwait(false);
    }

    /// <summary>Closes the connection on purpose. State becomes <c>Disconnected</c>.</summary>
    public void Disconnect()
    {
        var connection = _connection;
        _connection = null;

        if (connection is not null)
        {
            connection.Lost -= OnConnectionLost;
            connection.Dispose();
        }

        State = PlatformConnectionState.Disconnected;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
        PlatformInfo = null;
        PlatformCapabilities = [];
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Single funnel for outbound calls. Refuses any method outside the frozen
    /// allow-list, so no caller can invent a method name by accident.
    /// </summary>
    private async Task<PlatformReply> CallAsync(string method, JsonObject? parameters, CancellationToken ct)
    {
        if (!PlatformWire.Methods.Allowed.Contains(method, StringComparer.Ordinal))
        {
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.MethodNotFound,
                $"'{method}' is outside the method set WEN Audio Bus is allowed to call");
        }

        var connection = _connection;
        if (connection is null)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        return await connection.CallAsync(method, parameters, _callTimeoutMs, ct).ConfigureAwait(false);
    }

    private void OnConnectionLost(string reason)
    {
        if (_disposed || State != PlatformConnectionState.Connected)
        {
            return;
        }

        // Degrade, do not retry and do not pretend. The Bus keeps working.
        State = PlatformConnectionState.Unavailable;
        LastError = "platform connection lost: " + reason;
        LastErrorCode = null;
    }

    private bool Abandon(int code, string? message)
    {
        var connection = _connection;
        _connection = null;

        if (connection is not null)
        {
            connection.Lost -= OnConnectionLost;
            connection.Dispose();
        }

        PlatformInfo = null;
        PlatformCapabilities = [];
        Fail(code, message ?? "the Platform handshake did not complete");
        return false;
    }

    private void Fail(int? code, string message)
    {
        State = PlatformConnectionState.Unavailable;
        LastError = message;
        LastErrorCode = code;
    }

    private static JsonObject ToParams(object payload) =>
        JsonNode.Parse(JsonSerializer.Serialize(payload, PlatformJson.Wire))!.AsObject();

    private static JsonObject TokenParams(string token) => new() { ["token"] = token };

    private static T? Deserialize<T>(JsonNode? node)
    {
        if (node is null)
        {
            return default;
        }

        try
        {
            return node.Deserialize<T>(PlatformJson.Wire);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static IReadOnlyList<T> DeserializeList<T>(JsonNode? node)
    {
        if (node is null)
        {
            return [];
        }

        try
        {
            return node.Deserialize<List<T>>(PlatformJson.Wire) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
```


## 11. `src/WenAudioBus/Integration/PlatformConnection.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：379 ／ sha256(前12)：`cfc3fb34f30c`

```csharp
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WenAudioBus.Integration;

/// <summary>
/// Outcome of one JSON-RPC call. A failure is data, not an exception, so a
/// caller cannot accidentally treat a failed call as a successful one.
/// </summary>
internal readonly record struct PlatformReply(JsonNode? Result, int Code, string? Message)
{
    /// <summary>
    /// True only when the host answered without an <c>error</c> member. A
    /// successful call may legitimately carry a null result.
    /// </summary>
    public bool IsSuccess => Message is null;

    public static PlatformReply Success(JsonNode? result) => new(result, 0, null);

    public static PlatformReply Failure(int code, string message) => new(null, code, message);

    public override string ToString() => IsSuccess ? "ok" : $"error {Code}: {Message}";
}

/// <summary>
/// One connection to a WEN Audio Platform host over the frozen Named Pipe /
/// JSON-RPC 2.0 transport: one UTF-8 JSON object per line, terminated by '\n',
/// capped at <see cref="PlatformWire.MaxFrameBytes"/>.
/// </summary>
/// <remarks>
/// <para>
/// This is a client for the contract, not a new protocol. The framing, the
/// envelope shape and the id-matching rule all come from the Platform source
/// (Framing.cs, PipeTransport.cs) and are re-checked against it by the harness.
/// </para>
/// <para>
/// Every failure path returns a <see cref="PlatformReply"/> instead of throwing
/// into the caller: the Bus has to keep controlling audio whether or not a
/// Platform host is listening (Product Constitution §9.3).
/// </para>
/// </remarks>
internal sealed class PlatformConnection : IDisposable
{
    private readonly NamedPipeClientStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<long, TaskCompletionSource<PlatformReply>> _pending = [];
    private readonly object _pendingGate = new();

    private Task? _readLoop;
    private long _nextId;
    private int _framesRead;
    private int _framesWritten;
    private volatile bool _closed;

    public PlatformConnection(string pipeName)
    {
        PipeName = pipeName;
        _stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    }

    public string PipeName { get; }

    public bool IsConnected => !_closed && SafeIsConnected();

    /// <summary>Frames actually read off the pipe. Evidence, not decoration.</summary>
    public int FramesRead => Volatile.Read(ref _framesRead);

    /// <summary>Frames actually written to the pipe.</summary>
    public int FramesWritten => Volatile.Read(ref _framesWritten);

    /// <summary>
    /// Raised once when the pipe drops for a reason we did not ask for — the
    /// host exited, crashed or went idle. Never raised by <see cref="Close"/>.
    /// </summary>
    public event Action<string>? Lost;

    /// <summary>Connects, then starts the read loop. Returns null on success, else a reason.</summary>
    public async Task<string?> OpenAsync(int timeoutMs, CancellationToken ct)
    {
        try
        {
            await _stream.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Close();
            return $"no Platform host answered on pipe '{PipeName}' within {timeoutMs} ms";
        }
        catch (OperationCanceledException)
        {
            Close();
            return "connect was cancelled";
        }
        catch (Exception ex)
        {
            Close();
            return $"pipe connect failed: {ex.GetType().Name}: {ex.Message}";
        }

        _readLoop = Task.Run(ReadLoopAsync, CancellationToken.None);
        return null;
    }

    /// <summary>
    /// Sends one request and waits for the matching response. Never throws: a
    /// timeout, a send failure and a host-side error all come back as a failed
    /// <see cref="PlatformReply"/> with the platform's own code where there is one.
    /// </summary>
    public async Task<PlatformReply> CallAsync(string method, JsonObject? parameters, int timeoutMs, CancellationToken ct)
    {
        if (_closed)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "connection is closed");
        }

        var id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<PlatformReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingGate)
        {
            _pending[id] = waiter;
        }

        var envelope = new PlatformRpcEnvelope
        {
            Id = JsonValue.Create(id),
            Method = method,
            Params = parameters,
        };

        try
        {
            await SendAsync(JsonSerializer.Serialize(envelope, PlatformJson.Wire), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' could not be sent: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            return await waiter.Task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' did not answer within {timeoutMs} ms");
        }
        catch (OperationCanceledException)
        {
            Forget(id);
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, $"'{method}' was cancelled");
        }
        catch (Exception ex)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Closes the pipe deliberately. Does not raise <see cref="Lost"/>.</summary>
    public void Close()
    {
        _closed = true;
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // Disposing an already-broken pipe is not an error worth reporting.
        }

        FailPending("platform connection closed");
    }

    public void Dispose()
    {
        Close();

        try
        {
            _writeLock.Dispose();
        }
        catch
        {
            // A send still in flight may hold the semaphore; leaking it is harmless.
        }
    }

    // ------------------------------------------------------------------

    private void Forget(long id)
    {
        lock (_pendingGate)
        {
            _pending.Remove(id);
        }
    }

    private void FailPending(string message)
    {
        List<TaskCompletionSource<PlatformReply>> waiters;
        lock (_pendingGate)
        {
            waiters = [.. _pending.Values];
            _pending.Clear();
        }

        foreach (var waiter in waiters)
        {
            waiter.TrySetResult(PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, message));
        }
    }

    private async Task SendAsync(string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length + 1 > PlatformWire.MaxFrameBytes)
        {
            throw new InvalidDataException($"frame exceeds {PlatformWire.MaxFrameBytes} bytes");
        }

        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
            Interlocked.Increment(ref _framesWritten);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        string? reason = null;

        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(chunk).ConfigureAwait(false);
                if (read == 0)
                {
                    reason = "the Platform host closed the pipe";
                    break;
                }

                for (var i = 0; i < read; i++)
                {
                    if (chunk[i] != (byte)'\n')
                    {
                        buffer.WriteByte(chunk[i]);
                        if (buffer.Length > PlatformWire.MaxFrameBytes)
                        {
                            reason = $"frame exceeded {PlatformWire.MaxFrameBytes} bytes";
                            break;
                        }

                        continue;
                    }

                    if (buffer.Length == 0)
                    {
                        continue;
                    }

                    var line = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                    buffer.SetLength(0);
                    Interlocked.Increment(ref _framesRead);
                    HandleFrame(line);
                }

                if (reason is not null)
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            reason = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            buffer.Dispose();
            var deliberate = _closed;
            FailPending("platform connection closed");

            if (!deliberate)
            {
                Lost?.Invoke(reason ?? "the Platform host went away");
            }
        }
    }

    private void HandleFrame(string line)
    {
        PlatformRpcEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<PlatformRpcEnvelope>(line, PlatformJson.Wire);
        }
        catch (JsonException)
        {
            // A frame we cannot parse is dropped; the contract resynchronises on
            // the next newline, so there is nothing else to do with it.
            return;
        }

        if (envelope?.Id is null)
        {
            // Notification. This adapter subscribes to no events, so there is
            // nothing to route it to.
            return;
        }

        long id;
        try
        {
            id = envelope.Id.GetValue<long>();
        }
        catch (Exception)
        {
            return;
        }

        TaskCompletionSource<PlatformReply>? waiter;
        lock (_pendingGate)
        {
            if (!_pending.Remove(id, out waiter))
            {
                return;
            }
        }

        if (envelope.Error is { } error)
        {
            waiter.TrySetResult(PlatformReply.Failure(error.Code, error.Message ?? "platform error"));
        }
        else
        {
            waiter.TrySetResult(PlatformReply.Success(envelope.Result));
        }
    }

    private bool SafeIsConnected()
    {
        try
        {
            return _stream.IsConnected;
        }
        catch
        {
            return false;
        }
    }
}
```


## 12. `src/WenAudioBus/Core/Plugins/Bridge/PluginBridgeProtocol.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：378 ／ sha256(前12)：`6eda54b3d5a9`

```csharp
namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// The frozen contract between the resident product and its plugin-host bridge process.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a bridge exists at all.</b> The V2-0 audit measured 67 qualified VST3 plugins on this
/// machine and found that 12 of them (18%) took the host process down. A plugin that kills its
/// host cannot be contained inside it — the only containment that actually works is a separate
/// address space. So the plugin runs in a child process of the product, and this file is the wire
/// between them.
/// </para>
/// <para>
/// <b>Why the layout is fixed numbers rather than a serialiser.</b> The audio exchange happens on
/// the audio thread, which may not allocate, may not block unboundedly and may not touch a file
/// (amendment §14.1). A fixed layout written straight into a mapped view is the only shape that
/// satisfies that: no allocation per exchange, no parsing, no length arithmetic on the hot path.
/// </para>
/// <para>
/// <b>Scope, and why this is not an N-12 violation.</b> V1 boundary N-12 confines IPC to the
/// Platform boundary under <c>Integration/</c>, so that the audio path, the settings store, the
/// view models and the tray never become IPC clients and the whole protocol surface stays in one
/// directory. This transport is a different thing in kind: it is a private parent/child channel
/// inside the product's own process family, it never touches the Platform, it opens no listening
/// socket and no named pipe, and it carries only the product's own audio blocks and commands. The
/// verifier pins both halves of that claim — the Platform keywords remain confined to
/// <c>Integration/</c>, and this directory is separately asserted to contain no Platform type, no
/// socket and no pipe, with an exact inventory of what it does open.
/// </para>
/// <para>
/// <b>Versioning.</b> The version is checked during the handshake, not assumed. A child that
/// reports a different version is refused rather than spoken to, because a layout mismatch would
/// be silent corruption rather than an error.
/// </para>
/// </remarks>
internal static class PluginBridgeProtocol
{
    /// <summary>Wire version. Bumped whenever any offset or command meaning changes.</summary>
    public const int Version = 1;

    /// <summary>
    /// The switch that turns the product executable into a bridge process.
    /// </summary>
    /// <remarks>
    /// The bridge is deliberately <b>the same executable</b> rather than a second project. Isolation
    /// comes from being a separate process, not from being a separate build: a child of this
    /// executable has its own address space, its own handle table and its own crash domain. Keeping
    /// it in one project also keeps the V1 invariant that the product is a single project with no
    /// package references intact.
    /// </remarks>
    public const string RoleArgument = "--plugin-host-bridge";

    /// <summary>Prefix for every kernel object the bridge creates.</summary>
    public const string ObjectNamePrefix = "WenBusPluginBridge.v1";

    // -----------------------------------------------------------------
    // Region layout. Offsets are absolute within the one mapped file.
    // -----------------------------------------------------------------

    /// <summary>Start of the control region.</summary>
    public const int ControlOffset = 0;

    /// <summary>
    /// Size of the control region, and also the alignment step for every later region.
    /// </summary>
    /// <remarks>
    /// A mapped view must start on the system allocation granularity, which is 64 KiB on Windows.
    /// Making the control region exactly that size means the audio regions can be opened as views
    /// at their natural offsets instead of needing a single view over the whole file.
    /// </remarks>
    public const int ControlSize = 64 * 1024;

    /// <summary>Start of the command payload, inside the control region.</summary>
    public const int PayloadOffset = 256;

    /// <summary>Bytes available for a command's payload.</summary>
    public const int PayloadCapacity = 32 * 1024;

    /// <summary>Start of the planar audio the product sends to the bridge.</summary>
    public const int AudioInOffset = ControlSize;

    /// <summary>Bytes per audio direction.</summary>
    /// <remarks>
    /// One mebibyte holds 32768 frames at 8 channels, which is far beyond any block the engine will
    /// produce (the V2-0 measurement was 1056 frames). Sizing it generously costs address space,
    /// not memory, and removes an entire class of "block did not fit" failure.
    /// </remarks>
    public const int AudioSize = 1024 * 1024;

    /// <summary>Start of the planar audio the bridge sends back.</summary>
    public const int AudioOutOffset = AudioInOffset + AudioSize;

    /// <summary>Total size of the mapped file.</summary>
    public const int TotalSize = AudioOutOffset + AudioSize;

    /// <summary>Largest frame count a single exchange may carry.</summary>
    public const int MaxAudioFrames = AudioSize / (sizeof(float) * MaxChannels);

    /// <summary>Largest channel count a single exchange may carry.</summary>
    public const int MaxChannels = 8;

    /// <summary>
    /// How long the audio thread will wait for the bridge to answer one block.
    /// </summary>
    /// <remarks>
    /// Bounded on purpose. Amendment §14.1 forbids <i>unbounded</i> blocking on the audio thread,
    /// not blocking as such: a synchronised round trip is how out-of-process processing works at
    /// all. The bound is what converts "the plugin hung" from a frozen product into a fault the
    /// engine can isolate. It is set far above the measured round trip and far below anything a
    /// person would notice.
    /// </remarks>
    public const int AudioExchangeTimeoutMs = 500;

    /// <summary>How long a control-plane command waits for its answer.</summary>
    public const int CommandTimeoutMs = 15000;

    /// <summary>How long a scan may take before the child is abandoned.</summary>
    /// <remarks>
    /// This is the timeout V2-0 could not implement in process (U-12): a plugin that hangs inside
    /// <c>getClassInfo</c> cannot be interrupted in the same process, but it can simply be
    /// abandoned along with the process it is hanging.
    /// </remarks>
    public const int ScanTimeoutMs = 60000;

    /// <summary>How long the parent waits for a freshly started child to report ready.</summary>
    public const int StartupTimeoutMs = 20000;
}

/// <summary>
/// Fixed offsets inside the control region.
/// </summary>
/// <remarks>
/// Kept as named constants rather than a mapped struct so the reader cannot drift from the writer
/// by a compiler-inserted padding byte. Every field is four bytes and every offset is a multiple
/// of four, so the layout is the same on both sides by construction.
/// </remarks>
internal static class PluginBridgeField
{
    /// <summary>Wire version the child is speaking.</summary>
    public const int Version = 0;

    /// <summary>What the child is doing; see <see cref="PluginBridgeState"/>.</summary>
    public const int State = 4;

    /// <summary>Incremented by the parent when it posts a command.</summary>
    public const int CommandSeq = 8;

    /// <summary>Set by the child to the sequence it has finished.</summary>
    public const int AckSeq = 12;

    /// <summary>Command code; see <see cref="PluginBridgeCommand"/>.</summary>
    public const int Command = 16;

    /// <summary>Result code; see <see cref="PluginBridgeStatus"/>.</summary>
    public const int Status = 20;

    /// <summary>Bytes used in the payload area, in both directions.</summary>
    public const int PayloadLength = 24;

    /// <summary>Latency the plugin reports, in samples.</summary>
    public const int LatencySamples = 28;

    /// <summary>Non-zero when the plugin has actually reported a latency.</summary>
    public const int LatencyKnown = 32;

    /// <summary>Tail blocks the plugin still owes.</summary>
    public const int TailBlocks = 36;

    /// <summary>Non-zero when the plugin reported an endless tail.</summary>
    public const int TailInfinite = 40;

    /// <summary>Channels the child was configured for.</summary>
    public const int Channels = 44;

    /// <summary>Largest block the child was configured for.</summary>
    public const int MaxBlockFrames = 48;

    /// <summary>Sample rate the child was configured for.</summary>
    public const int SampleRate = 52;

    /// <summary>Non-zero when the plugin exposes an edit controller.</summary>
    public const int HasController = 56;

    /// <summary>Number of parameters the plugin exposes.</summary>
    public const int ParameterCount = 60;

    /// <summary>Last fault code the child recorded.</summary>
    public const int FaultCode = 64;

    /// <summary>Frames in the audio exchange currently in flight.</summary>
    public const int AudioFrames = 68;

    /// <summary>Channels in the audio exchange currently in flight.</summary>
    public const int AudioChannels = 72;

    /// <summary>Audio exchanges completed, used to detect a stale answer.</summary>
    public const int AudioSeq = 76;

    /// <summary>Child process id, for diagnostics.</summary>
    public const int ChildProcessId = 80;

    /// <summary>Child liveness counter, incremented on every service loop turn.</summary>
    public const int Heartbeat = 84;

    /// <summary>
    /// Tail blocks the plugin declared when it was configured.
    /// </summary>
    /// <remarks>
    /// Kept separately from <see cref="TailBlocks"/> because the two answer different questions.
    /// The remaining count says whether the tail has finished; the declared count says whether
    /// there is a tail at all. The engine needs the second one to decide whether to enter the Tail
    /// state, and it must not be confused by a counter that has already run down.
    /// </remarks>
    public const int TailDeclaredBlocks = 88;

    /// <summary>Per-exchange flags, cleared once consumed.</summary>
    public const int AudioFlags = 92;

    /// <summary>First integer argument of a command.</summary>
    public const int ArgI0 = 96;

    /// <summary>Second integer argument of a command.</summary>
    public const int ArgI1 = 100;

    /// <summary>Third integer argument of a command.</summary>
    public const int ArgI2 = 104;

    /// <summary>Fourth integer argument of a command.</summary>
    public const int ArgI3 = 108;

    /// <summary>First double argument of a command.</summary>
    public const int ArgD0 = 112;

    /// <summary>Second double argument of a command.</summary>
    public const int ArgD1 = 120;

    /// <summary>First integer result of a command.</summary>
    public const int ResultI0 = 128;

    /// <summary>Second integer result of a command.</summary>
    public const int ResultI1 = 132;

    /// <summary>First double result of a command.</summary>
    public const int ResultD0 = 136;

    /// <summary>Highest offset this class defines, used to sanity-check the control region size.</summary>
    public const int HighestOffset = ResultD0 + 8;
}

/// <summary>Bits in <see cref="PluginBridgeField.AudioFlags"/>.</summary>
internal static class PluginBridgeAudioFlag
{
    /// <summary>
    /// The parent wants the plugin's tail counter re-armed before this block is produced.
    /// </summary>
    /// <remarks>
    /// Set when the engine decides a tail is about to begin, cleared by the child once it has been
    /// honoured. Sending it in the same exchange as the audio means the re-arm costs no round trip.
    /// </remarks>
    public const int RearmTail = 1;
}

/// <summary>What the bridge process is currently doing.</summary>
internal static class PluginBridgeState
{
    /// <summary>The child is starting up and has not yet read its command line.</summary>
    public const int Starting = 0;

    /// <summary>The child is waiting for work.</summary>
    public const int Idle = 1;

    /// <summary>The child is inside a command.</summary>
    public const int Busy = 2;

    /// <summary>The child recorded a fault; it is still alive but its plugin is not usable.</summary>
    public const int Faulted = 3;

    /// <summary>The child is shutting down.</summary>
    public const int Stopping = 4;
}

/// <summary>Commands the parent can post to the bridge.</summary>
internal static class PluginBridgeCommand
{
    /// <summary>Handshake. Answers with the wire version and the child's process id.</summary>
    public const int Ping = 1;

    /// <summary>Loads a module and creates the class at <c>ArgI0</c>.</summary>
    public const int Load = 2;

    /// <summary>Destroys the instance and releases the module.</summary>
    public const int Unload = 3;

    /// <summary>Configures the plugin: <c>ArgI0</c> sample rate, <c>ArgI1</c> channels, <c>ArgI2</c> max frames.</summary>
    public const int Configure = 4;

    /// <summary>Sets the host's bypass decision; <c>ArgI0</c> is 0 or 1.</summary>
    public const int SetBypass = 5;

    /// <summary>Reads one parameter's description into the payload; <c>ArgI0</c> is the index.</summary>
    public const int GetParameterInfo = 6;

    /// <summary>Reads a parameter; <c>ArgI0</c> index, <c>ArgD0</c> value in, <c>ResultD0</c> value out.</summary>
    public const int SetParameter = 7;

    /// <summary>Writes the plugin state into the payload.</summary>
    public const int GetState = 8;

    /// <summary>Reads the plugin state from the payload.</summary>
    public const int SetState = 9;

    /// <summary>Creates and shows the plugin editor.</summary>
    public const int OpenEditor = 10;

    /// <summary>Destroys the plugin editor.</summary>
    public const int CloseEditor = 11;

    /// <summary>Refreshes the telemetry fields from the live instance.</summary>
    public const int GetTelemetry = 12;

    /// <summary>Scans roots listed in the payload and writes the result back into it.</summary>
    public const int Scan = 13;

    /// <summary>Clears the plugin's internal state without recreating it.</summary>
    public const int Reset = 14;

    /// <summary>Ends the service loop and exits the process.</summary>
    public const int Shutdown = 15;

    /// <summary>
    /// Creates the editor as a child of the HWND sent in the payload and answers with its own
    /// handle in the payload, so the product can embed the plugin's UI in its own layout.
    /// </summary>
    public const int AttachEditor = 16;
}

/// <summary>Result codes a bridge command can return.</summary>
internal static class PluginBridgeStatus
{
    /// <summary>The command completed.</summary>
    public const int Ok = 0;

    /// <summary>The command is not understood by this wire version.</summary>
    public const int UnknownCommand = -1;

    /// <summary>An argument was missing or out of range.</summary>
    public const int BadArgument = -2;

    /// <summary>No instance is loaded.</summary>
    public const int NotLoaded = -3;

    /// <summary>The plugin itself refused or faulted.</summary>
    public const int PluginFault = -4;

    /// <summary>The child failed in its own code.</summary>
    public const int Internal = -5;

    /// <summary>The instance has not been configured yet.</summary>
    public const int NotConfigured = -6;
}

/// <summary>
/// The failure the remote stage raises when the bridge cannot answer.
/// </summary>
/// <remarks>
/// Deliberately an exception rather than a status value: the engine's fault containment is driven
/// by an exception escaping a stage, so this is the shape that makes out-of-process failure behave
/// exactly like in-process failure — the stage leaves the chain, that block is silenced, the rest
/// of the chain keeps running, and the engine stays in one of the five states.
/// </remarks>
internal sealed class PluginBridgeException : Exception
{
    public PluginBridgeException(string message)
        : base(message)
    {
    }
}
```


## 13. `src/WenAudioBus/Core/Plugins/IsolatedPluginScanner.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：422 ／ sha256(前12)：`02cb3ffd6b7f`

```csharp
﻿using System.Diagnostics;
using System.IO;
using System.Text;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Scans the VST3 folders without running a single line of plugin code in this process.
/// </summary>
/// <remarks>
/// <para>
/// The folder walk happens here; each candidate is then handed to a child of this executable
/// (<see cref="PluginScanPayload.Argument"/>), which loads the module, reads its factory, prints
/// one line and exits. A module that crashes takes the child, not the product, and is recorded as
/// a failed entry with the exit code.
/// </para>
/// <para>
/// <b>Why this exists at all.</b> The in-process scanner is not safe against real plugins: on this
/// machine ten WaveShell modules raise an access violation inside <c>GetPluginFactory</c>. The old
/// comment claiming "no module is instantiated, so a plugin that crashes on load cannot affect
/// this step" was wrong 鈥?loading a module to read its factory is already running its code.
/// </para>
/// <para>
/// The child is given a timeout. A module that hangs instead of crashing would otherwise stall the
/// scan forever; the child is ours, started a moment ago for this one question, so ending it is
/// not the same act as ending one of the user's applications.
/// </para>
/// </remarks>
internal sealed class IsolatedPluginScanner
{
    /// <summary>
    /// The time one module gets. Factory-only reading measured 20 s as enough; the probe now also
    /// instantiates every audio class to ask for its editor, and a shell that publishes a dozen
    /// plugins legitimately needs longer. A module that overruns is killed — its factory line is
    /// salvaged and only its tags are lost — so the cost of a generous bound is one slower first
    /// scan, not a wrong catalog.
    /// </summary>
    private static readonly TimeSpan PerModuleTimeout = TimeSpan.FromSeconds(35);

    private readonly PluginScanner _enumerator = new();
    private readonly string _hostPath;

    /// <param name="hostPath">The executable to re-launch. Defaults to this process's own image.</param>
    /// <param name="trace">Optional diagnostic sink.</param>
    public IsolatedPluginScanner(string? hostPath = null, Action<string>? trace = null)
    {
        _hostPath = hostPath ?? Environment.ProcessPath ?? string.Empty;
        Trace = trace;
    }

    /// <summary>Optional diagnostic sink for folder-level problems.</summary>
    public Action<string>? Trace { get; }

    /// <summary>Progress text for the UI, raised once per candidate.</summary>
    public Action<string>? Progress { get; set; }

    /// <summary>
    /// Where remembered results are kept. Null means every module is read every time, which is
    /// the behaviour this type had before and the behaviour a caller gets by not setting this.
    /// </summary>
    public PluginIndexStore? Index { get; set; }

    /// <summary>
    /// How old a remembered <i>failure</i> may be before the module is asked again.
    /// </summary>
    /// <remarks>
    /// A success is worth remembering indefinitely: the module answered, and nothing about leaving
    /// it alone can change that. A failure is different — it may have been a one-off crash, a
    /// child that lost a race, or a plugin that has since been repaired without its binary
    /// changing in any way the fingerprint can see. Remembering it forever would turn one bad
    /// moment into a permanent absence, and the user would have to know to press rescan to find
    /// out. A week is long enough that a genuinely broken module is not retried on every launch,
    /// and short enough that a repaired one comes back on its own.
    /// </remarks>
    public static readonly TimeSpan FailureRetryAfter = TimeSpan.FromDays(7);

    /// <summary>
    /// Read every module even when the index already knows it.
    /// </summary>
    /// <remarks>
    /// The question the index cannot answer is "did somebody replace this file without changing
    /// its length or its timestamp". Pressing rescan is how a user asks it, and the answer is
    /// written back over whatever was remembered.
    /// </remarks>
    public bool ForceRescan { get; set; }

    /// <summary>How many modules of the last scan were answered from the index.</summary>
    public int LastScanFromIndex { get; private set; }

    /// <summary>How many modules of the last scan were actually read.</summary>
    public int LastScanProbed { get; private set; }

    /// <summary>
    /// Which modules the last scan had to read. A module that appears here on every run is a
    /// fingerprint that never holds still, which is worth knowing rather than assuming.
    /// </summary>
    public IReadOnlyList<string> LastProbedPaths => _probedPaths;

    private readonly List<string> _probedPaths = [];

    /// <summary>
    /// How many modules are read at once.
    /// </summary>
    /// <remarks>
    /// Each module is a child process of this executable, so the limit is really "how many WPF
    /// processes is it acceptable to start at once". Three is measured, not guessed: the scan is
    /// latency-bound (process start plus the plugin's own initialisation), and three takes a
    /// seventy-module scan from about two minutes to well under one without holding more than
    /// three children at a time. One child per module would start seventy at once and is not a
    /// behaviour this product wants on a user's machine.
    /// </remarks>
    private const int MaxParallel = 3;

    /// <summary>Reads every candidate under <paramref name="roots"/>, up to three children at a time.</summary>
    public IReadOnlyList<PluginScanEntry> Scan(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);

        var candidates = _enumerator.EnumerateCandidates(roots).ToList();
        var entries = new PluginScanEntry[candidates.Count];
        var remembered = new PluginIndexEntry?[candidates.Count];

        // What the index already knows, keyed by candidate. Loaded once rather than per module:
        // the folder walk is the part that has to happen every time, and the answers are already
        // on disk.
        var known = new Dictionary<string, PluginIndexEntry>(StringComparer.OrdinalIgnoreCase);
        if (Index is not null && !ForceRescan)
        {
            var loaded = Index.Load();
            if (loaded.State == PluginIndexState.Loaded)
            {
                foreach (var entry in loaded.Index.Entries)
                {
                    known[entry.Path] = entry;
                }
            }
        }

        int finished = 0;
        int fromIndex = 0;

        lock (_probedPaths)
        {
            _probedPaths.Clear();
        }

        Parallel.For(
            0,
            candidates.Count,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallel },
            index =>
            {
                var candidate = candidates[index];
                var fingerprint = PluginIndexStore.FingerprintOf(candidate);

                if (!ForceRescan
                    && !string.Equals(fingerprint, "missing", StringComparison.Ordinal)
                    && known.TryGetValue(candidate, out var cached)
                    && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal)
                    && (cached.Module is not null || FailureIsStillFresh(cached)))
                {
                    entries[index] = FromIndex(cached);
                    remembered[index] = cached;
                    Interlocked.Increment(ref fromIndex);
                }
                else
                {
                    var entry = Inspect(candidate);
                    entries[index] = entry;
                    remembered[index] = ToIndex(candidate, fingerprint, entry);

                    lock (_probedPaths)
                    {
                        _probedPaths.Add(candidate);
                    }
                }

                // Reported after the module is done, so the number is "modules read", not
                // "modules started" - a progress line that outruns the work is a lie.
                int done = Interlocked.Increment(ref finished);
                Progress?.Invoke($"{done}/{candidates.Count}  {System.IO.Path.GetFileName(candidate)}");
            });

        LastScanFromIndex = fromIndex;
        LastScanProbed = candidates.Count - fromIndex;

        // Written only for the candidates that exist now. A module that has been uninstalled
        // leaves nothing behind, so the index cannot grow without bound on a machine where
        // plugins come and go.
        Index?.Save(remembered.Where(entry => entry is not null).Select(entry => entry!));

        return entries;
    }

    /// <summary>Whether a remembered failure is recent enough to be believed.</summary>
    private static bool FailureIsStillFresh(PluginIndexEntry cached)
    {
        if (cached.ScannedUtc <= 0)
        {
            return false;
        }

        var scanned = new DateTimeOffset(cached.ScannedUtc, TimeSpan.Zero);
        return DateTimeOffset.UtcNow - scanned < FailureRetryAfter;
    }

    /// <summary>Rebuilds a scan entry from what the index remembered.</summary>
    private static PluginScanEntry FromIndex(PluginIndexEntry remembered)
    {
        var module = remembered.Module;

        if (module is null)
        {
            return new PluginScanEntry(
                remembered.Path, null, remembered.Failure ?? "the module could not be read");
        }

        var classes = module.Classes
            .Select(c => new PluginClass(c.Name, c.Category, c.ClassIndex, c.ClassId, c.Kind, c.HasView))
            .ToList();

        var descriptor = new PluginDescriptor(
            module.BinaryPath,
            module.BundlePath,
            module.Vendor,
            module.VendorUrl,
            module.VendorEmail,
            module.FactoryFlags,
            classes);

        return new PluginScanEntry(remembered.Path, descriptor, null);
    }

    /// <summary>Records what a scan just found, failures included.</summary>
    private static PluginIndexEntry ToIndex(string candidate, string fingerprint, PluginScanEntry entry)
    {
        var descriptor = entry.Descriptor;

        var module = descriptor is null
            ? null
            : new PluginIndexModule(
                descriptor.BinaryPath,
                descriptor.BundlePath,
                descriptor.Vendor,
                descriptor.VendorUrl,
                descriptor.VendorEmail,
                descriptor.FactoryFlags,
                descriptor.Classes
                    .Select(c => new PluginIndexClass(c.Name, c.Category, c.ClassIndex, c.ClassId, c.Kind, c.HasView))
                    .ToList());

        return new PluginIndexEntry(
            candidate, fingerprint, module, entry.Failure, DateTimeOffset.UtcNow.UtcTicks);
    }

    /// <summary>Reads one module in a child process.</summary>
    public PluginScanEntry Inspect(string candidate)
    {
        if (string.IsNullOrWhiteSpace(_hostPath) || !File.Exists(_hostPath))
        {
            return new PluginScanEntry(candidate, null, "the probe executable could not be located");
        }

        var start = new ProcessStartInfo(_hostPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(PluginScanPayload.Argument);
        start.ArgumentList.Add(candidate);

        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null)
            {
                return new PluginScanEntry(candidate, null, "the probe could not be started");
            }

            // Read before waiting: a probe that fills the pipe would otherwise deadlock.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();

            bool timedOut = false;

            if (!process.WaitForExit((int)PerModuleTimeout.TotalMilliseconds))
            {
                TryKill(process);
                timedOut = true;
            }

            var stdout = output.GetAwaiter().GetResult();
            var stderr = error.GetAwaiter().GetResult();

            // The probe prints its factory line first and only then starts asking plugins for
            // editor views, so a module that hangs or faults while answering that second question
            // has already delivered its catalog entry. Salvaging it here is the difference between
            // "this plugin has no tags yet" and "this plugin vanished from the list".
            //
            // A module is free to print its own chatter to stdout, so the payload line is found by
            // trying to read it rather than by trusting its position.
            var lines = stdout
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            PluginScanEntry? entry = null;
            string? parseError = null;
            int payloadLine = -1;

            for (int i = 0; i < lines.Length; i++)
            {
                if (PluginScanPayload.TryParse(lines[i], candidate, out var parsed, out var why))
                {
                    entry = parsed;
                    payloadLine = i;
                    break;
                }

                parseError ??= why;
            }

            if (entry is null)
            {
                if (timedOut)
                {
                    return new PluginScanEntry(
                        candidate,
                        null,
                        $"the module did not answer within {PerModuleTimeout.TotalSeconds:0} s and was isolated");
                }

                // A probe that died without printing a single readable line: the exit code is the
                // only thing it left, and "crashed" and "refused" are different sentences on
                // purpose — one is the module's doing, the other is ours.
                if (process.ExitCode != 0)
                {
                    return NoAnswerEntry(candidate, process.ExitCode, stderr);
                }

                Trace?.Invoke($"{candidate}: {parseError}");
                return new PluginScanEntry(candidate, null, parseError ?? "the probe returned nothing readable");
            }

            string? viewLine = null;
            for (int i = payloadLine + 1; i < lines.Length; i++)
            {
                if (PluginScanViewPayload.TryParse(lines[i]) is { Count: > 0 })
                {
                    viewLine = lines[i];
                    break;
                }
            }

            return MergeViewAnswers(entry, viewLine);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Trace?.Invoke($"{candidate}: probe failed: {ex.GetType().Name}: {ex.Message}");
            return new PluginScanEntry(candidate, null, $"the probe failed: {ex.GetType().Name}");
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>The entry for a probe that died before printing anything.</summary>
    private PluginScanEntry NoAnswerEntry(string candidate, int exitCode, string stderr)
    {
        var code = (uint)exitCode;
        Trace?.Invoke($"{candidate}: probe exited 0x{code:X8} {stderr}".Trim());
        return new PluginScanEntry(
            candidate,
            null,
            $"the module crashed the scanner (0x{code:X8}); it is isolated");
    }

    /// <summary>Folds the probe's second line — the view answers — into the classes it described.</summary>
    private static PluginScanEntry MergeViewAnswers(PluginScanEntry entry, string? viewLine)
    {
        if (entry.Descriptor is not { } descriptor)
        {
            return entry;
        }

        var answers = PluginScanViewPayload.TryParse(viewLine);
        if (answers is null || answers.Count == 0)
        {
            return entry;
        }

        var byIndex = answers
            .GroupBy(a => a.ClassIndex)
            .ToDictionary(g => g.Key, g => g.First().HasView);

        var classes = descriptor.Classes
            .Select(c => byIndex.TryGetValue(c.ClassIndex, out var hasView)
                ? c with { HasView = hasView }
                : c)
            .ToList();

        return entry with { Descriptor = descriptor with { Classes = classes } };
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
        catch (Exception)
        {
            // The child is already gone, or the handle is closing. Either way nothing is owed.
        }
    }
}
```


## 14. `src/WenAudioBus/Core/Plugins/PluginCreateProbe.cs`

- 仓库：`E:/WEN/WENAudioBus-V3` @ `eaedb8c`
- 行数：407 ／ sha256(前12)：`adccbe108ced`

```csharp
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Asks one question about one plugin before the product commits to running it: does loading and
/// processing it survive, when it is done somewhere that cannot take the product down?
/// </summary>
/// <remarks>
/// <para>
/// <b>The problem this answers.</b> Plugins are inserted in this process, because a per-block round
/// trip to a child was measured to crackle. That is the right choice for sound and the wrong choice
/// for safety: a plugin is native code, and native code that faults takes the whole product with
/// it. Measured on this machine, adding TDR Nova ended the process with 0xC0000005 inside
/// <c>Vst3ProcessorInstance.LoadAndCreate</c> — one click, product gone, no message.
/// </para>
/// <para>
/// So the create is done twice: once in a short-lived child, which is allowed to die, and then —
/// only if the child came back clean — in this process, where it stays for the audio. The child
/// answers with one line, and the answer is remembered, so a plugin the user adds twice is probed
/// once.
/// </para>
/// <para>
/// <b>What it does not promise.</b> A plugin that survives being created can still fault later, on a
/// parameter or on a particular block; no probe can see that coming. What this removes is the
/// common case — a module that cannot be created at all — and it turns it from a dead product into
/// a named refusal.
/// </para>
/// </remarks>
internal static class PluginCreateProbe
{
    /// <summary>The argument that turns a second instance into a create probe.</summary>
    public const string Argument = "--plugin-create-probe";

    /// <summary>How long one plugin is given to answer before the child is ended.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static readonly Dictionary<(string Path, int ClassIndex), ProbeResult> Cache = [];

    private static readonly object Gate = new();

    /// <summary>True when this invocation is the probe rather than the product.</summary>
    public static bool IsProbeInvocation(string[] args) =>
        args.Length > 0 && args[0].Equals(Argument, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs the probe in a child of <paramref name="hostPath"/>, once per plugin, and returns what
    /// it found. Never throws and never returns null: a failure to *run* the probe is reported as a
    /// failure to *clear* the plugin, which is the honest answer — the product cannot know either
    /// way, and guessing that it is safe is the one mistake that costs a session.
    /// </summary>
    public static ProbeResult Run(string hostPath, string binaryPath, int classIndex)
    {
        var key = (binaryPath, classIndex);

        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var remembered))
            {
                return remembered;
            }
        }

        var result = RunCore(hostPath, binaryPath, classIndex);

        // A child that died without answering is a suspicion, not a verdict. Two attempts are
        // cheaper than a plugin the user cannot add: the second run either answers, which settles
        // it, or dies the same way, which is the "this module really cannot be created" case the
        // refusal is for. Measured here, the flaky ones answer on the retry.
        if (result.Crashed)
        {
            var again = RunCore(hostPath, binaryPath, classIndex);

            if (again.Usable)
            {
                result = again;
            }
        }

        lock (Gate)
        {
            Cache[key] = result;
        }

        return result;
    }

    private static ProbeResult RunCore(string hostPath, string binaryPath, int classIndex)
    {
        if (string.IsNullOrWhiteSpace(hostPath) || !File.Exists(hostPath))
        {
            return ProbeResult.Refused("找不到可用来试加载的宿主程序");
        }

        var start = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(binaryPath);
        start.ArgumentList.Add(classIndex.ToString(CultureInfo.InvariantCulture));

        try
        {
            using var child = Process.Start(start);
            if (child is null)
            {
                return ProbeResult.Refused("试加载进程没有启动");
            }

            var output = new StringBuilder();
            var error = new StringBuilder();

            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    output.AppendLine(e.Data);
                }
            };

            child.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    error.AppendLine(e.Data);
                }
            };

            child.BeginOutputReadLine();
            child.BeginErrorReadLine();

            if (!child.WaitForExit((int)Timeout.TotalMilliseconds))
            {
                try
                {
                    child.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                return ProbeResult.Refused($"试加载超时（超过 {Timeout.TotalSeconds:0} 秒）");
            }

            child.WaitForExit();

            return Verdict(FirstMeaningfulLine(output.ToString()), child.ExitCode, error.ToString());
        }
        catch (Exception ex)
        {
            return ProbeResult.Refused($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// What a finished child's answer means: its line, its exit code, and what it printed on the
    /// way out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The line outranks the exit code, and that order is the whole of this method.</b> The child
    /// answers first and tears itself down afterwards, so a fault on the way out happens after the
    /// question has been answered. Reading the exit code first turns it into "the plugin crashed" —
    /// and that is not hypothetical: measured on this machine, Accentize's modules answered
    /// "create: ok" and then ended with 0xC0000005 inside <c>coreclr</c> once in twelve runs, which
    /// refused a plugin that had just processed a block cleanly. One vendor's whole catalogue can
    /// look broken that way, a module at a time.
    /// </para>
    /// <para>
    /// A child that died without answering is still a refusal. That is the case this probe exists
    /// for, and the same fault in this process would be the end of the session.
    /// </para>
    /// </remarks>
    internal static ProbeResult Verdict(string line, int exitCode, string errorText)
    {
        if (line.StartsWith("create: ok", StringComparison.OrdinalIgnoreCase))
        {
            return ProbeResult.Cleared(line);
        }

        if (line.StartsWith("create: failed", StringComparison.OrdinalIgnoreCase))
        {
            return ProbeResult.Refused(line);
        }

        if (exitCode != 0)
        {
            // A child that died prints whatever the runtime printed on the way out, which for a
            // native fault is a stack trace nobody needs in a status line. The first two lines are
            // the answer — "Fatal error." and the code — and the rest is noise.
            var detail = Summary(errorText) is { Length: > 0 } summary
                ? summary
                : line.Length > 0 ? Summary(line) : string.Empty;

            // Only a native fault is called a crash. A child that ended with a small code of its own
            // — an argument it could not parse, a runtime that would not start — says nothing about
            // the plugin, and telling the user their plugin crashed would be a guess dressed as a
            // finding.
            return IsNativeFault(exitCode)
                ? ProbeResult.Faulted(exitCode, detail)
                : ProbeResult.Refused($"试加载进程以 {exitCode} 退出"
                    + (detail.Length > 0 ? $"：{detail}" : string.Empty));
        }

        return ProbeResult.Refused(line.Length > 0 ? line : "试加载进程没有返回结果");
    }

    /// <summary>
    /// Whether an exit code is the shape Windows gives a process that faulted: an NTSTATUS, which is
    /// negative as a signed integer and <c>0xC0000000</c> or above as unsigned.
    /// </summary>
    internal static bool IsNativeFault(int exitCode) => exitCode < 0 || (uint)exitCode >= 0xC0000000;

    /// <summary>The first two non-empty lines of a crash report, on one line.</summary>
    private static string Summary(string text)
    {
        var lines = text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static raw => raw.Trim())
            .Where(static raw => raw.Length > 0)
            .Take(2)
            .ToList();

        return lines.Count == 0 ? string.Empty : string.Join(" · ", lines);
    }

    private static string FirstMeaningfulLine(string text)
    {
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length > 0)
            {
                return line;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The child's half: create the plugin, configure it, run one block, print the answer, exit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every exit goes through <see cref="Answer"/>, which writes the line and then ends the
    /// process where it stands. The exit code is still part of the answer — a module that faults
    /// before it can print has nothing to say — but the answer is written first, and nothing runs
    /// after it.
    /// </para>
    /// <para>
    /// <b>Why nothing may run after the answer.</b> The one thing this probe must never get wrong is
    /// turning a plugin that worked into a refusal. What happens after the line is written cannot
    /// change the verdict, so it must be able to fault without being read as one — and it does
    /// fault: Accentize's modules ended with 0xC0000005 inside <c>coreclr</c> roughly once in twelve
    /// runs, on the way out of <see cref="Vst3ProcessorInstance.Destroy"/> or in the runtime's own
    /// shutdown, after the block had processed cleanly. Leaving through the kernel, with no managed
    /// unwind and no DLL detach, removes that whole class of ending.
    /// </para>
    /// </remarks>
    public static int RunAsChild(string[] args)
    {
        if (args.Length < 3)
        {
            return Answer("create: failed  reason: usage: --plugin-create-probe <module> <classIndex>");
        }

        var path = args[1];
        if (!int.TryParse(args[2], out int classIndex))
        {
            return Answer("create: failed  reason: bad class index");
        }

        try
        {
            var descriptor = Vst3ModuleReader.TryRead(path, path, null, out var readFailure);
            if (descriptor is null)
            {
                return Answer($"create: failed  reason: {readFailure ?? "the module could not be read"}");
            }

            var chosen = descriptor.Classes.FirstOrDefault(c => c.ClassIndex == classIndex);
            if (chosen is null)
            {
                return Answer($"create: failed  reason: no class {classIndex} "
                    + $"of {descriptor.Classes.Count} in this module");
            }

            var instance = Vst3ProcessorInstance.TryCreate(descriptor, chosen, out var createFailure);
            if (instance is null)
            {
                return Answer($"create: failed  reason: {createFailure ?? "the instance could not be created"}");
            }

            try
            {
                var format = DspFormat.Create(48000, 2, 1024);

                if (!instance.Configure(format))
                {
                    return Answer($"create: failed  reason: "
                        + $"{instance.ConfigureFailure ?? "the plugin refused this format"}");
                }

                var input = new float[1024 * 2];
                var output = new float[1024 * 2];
                for (int i = 0; i < input.Length; i++)
                {
                    input[i] = 0.1f;
                }

                var outcome = instance.Process(input, output, 1024, 2);

                return Answer("create: ok  status: " + outcome.Status
                    + $"  latency: {instance.LatencySamples}"
                    + $"  tail: {instance.TailSamples}"
                    + (string.IsNullOrEmpty(outcome.Detail) ? string.Empty : "  detail: " + outcome.Detail));
            }
            finally
            {
                instance.Destroy();
            }
        }
        catch (Exception ex)
        {
            return Answer($"create: failed  reason: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes the one line the parent is waiting for and ends the process where it stands.
    /// </summary>
    /// <remarks>
    /// Terminating rather than returning is deliberate: a plugin instance is still alive at this
    /// point, and both <see cref="Vst3ProcessorInstance.Destroy"/> and the runtime's shutdown run
    /// code the plugin owns. Measured here, that code faults once in a dozen runs on Accentize's
    /// modules — after the answer, which is why the answer has to be the last thing that happens.
    /// The process is a throwaway child with nothing to save, so an abrupt end costs nothing and
    /// removes the fault from the verdict.
    /// </remarks>
    private static int Answer(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();

        NativeProcess.Terminate(NativeProcess.Current(), 0);

        // Only reached if terminating failed, in which case the caller's Environment.Exit is the
        // fallback and the line is already on the pipe either way.
        return 0;
    }

    /// <summary>The two kernel calls that end the child without unwinding anything.</summary>
    private static class NativeProcess
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        public static IntPtr Current() => GetCurrentProcess();

        public static void Terminate(IntPtr process, uint exitCode)
        {
            try
            {
                TerminateProcess(process, exitCode);
            }
            catch
            {
                // A missing kernel32 cannot happen on this platform; a refusal to terminate is
                // handled by the caller's fallback.
            }
        }
    }

    /// <summary>Forgets every remembered answer. Tests only.</summary>
    internal static void ClearCache()
    {
        lock (Gate)
        {
            Cache.Clear();
        }
    }
}

/// <summary>What the pre-flight probe found out about one plugin.</summary>
internal sealed record ProbeResult(bool Usable, bool Crashed, string Text)
{
    public static ProbeResult Cleared(string text) => new(true, false, text);

    public static ProbeResult Refused(string reason) => new(false, false, reason);

    public static ProbeResult Faulted(int exitCode, string detail) =>
        new(false, true, $"{(detail.Length > 0 ? detail + " · " : string.Empty)}exit code {exitCode}");
}
```


---

# C. 补充上下文（闭环 2 必需：上报契约定义）


## 15. `src/WEN.Audio.Contracts/ToolModel.cs`

- 仓库：`E:/项目/platform` @ `cb4ec0b`
- 行数：637 ／ sha256(前12)：`819cf4186d3a`

```csharp
using System.Text.Json.Nodes;

namespace WEN.Audio.Contracts;

/// <summary>
/// 本机工具类型。Platform 发现的对象统一用这个枚举分类，
/// 但不允许把"发现了一个软件"当成"发现了这个软件的能力"——能力在
/// <see cref="ToolCapability"/> 里单独表达，见 docs/Spec/tool-catalog.md。
/// </summary>
public enum ToolKind
{
    /// <summary>独立安装的软件（注册表 Uninstall 项可查）。</summary>
    Application = 0,

    /// <summary>VST3 插件（.vst3 bundle 或裸 DLL）。</summary>
    Vst3Plugin = 1,

    /// <summary>VST2 插件（.dll，兼容性受限，见 tool-catalog.md）。</summary>
    Vst2Plugin = 2,

    /// <summary>音源 / 采样库（带库描述文件，可被宿主识别为"库"）。</summary>
    SampleLibrary = 3,

    /// <summary>插件预设（.vstpreset / .fxp / .fxb 集合）。</summary>
    Preset = 4,

    /// <summary>本地 AI 模型文件（gguf / safetensors / ollama manifest）。</summary>
    LocalModel = 5,

    /// <summary>命令行工具（PATH 内可执行文件）。</summary>
    CliTool = 6,

    /// <summary>SDK / API（.NET 程序集、头文件、Python 包等）。</summary>
    Sdk = 7,

    /// <summary>自动化脚本（.ps1 / .py / .bat 等）。</summary>
    AutomationScript = 8,

    /// <summary>
    /// 素材目录：有成规模的音频内容，但没有库描述文件。
    /// 与 <see cref="SampleLibrary"/> 的区别不是"好坏"，而是"能不能被宿主当库加载"：
    /// 没有描述文件，宿主不认识它，只能当普通文件夹浏览。
    /// </summary>
    SampleDirectory = 9,

    /// <summary>无法归类但确实存在的对象。</summary>
    Unknown = 99,
}

/// <summary>
/// 工具条目状态。与 <see cref="VerificationLevel"/> 正交：
/// 状态说"东西还在不在"，验证等级说"我们确认到什么程度"。
/// </summary>
public enum ToolState
{
    /// <summary>在最近一次扫描中确认存在。</summary>
    Active = 0,

    /// <summary>上次见过，本次扫描所有已知位置都不存在（可能是卸载/移动/盘未插）。</summary>
    Missing = 1,

    /// <summary>位置变了，但身份（CID / 名称+厂商）匹配，已更新路径。</summary>
    Moved = 2,

    /// <summary>所在卷离线，不能判为卸载。</summary>
    OfflineVolume = 3,

    /// <summary>需要人工确认（同名多份、证据冲突）。</summary>
    NeedsReview = 4,
}

/// <summary>
/// 验证等级。整数有序：只有真正做过对应动作才能升到该等级。
/// 禁止把"文件存在"写成"可完整控制"。
/// </summary>
public enum VerificationLevel
{
    /// <summary>已发现：文件或注册表项存在，除此之外一无所知。</summary>
    Discovered = 0,

    /// <summary>已识别：能读出名称、版本、厂商等可用于说明书的信息。</summary>
    Identified = 1,

    /// <summary>已验证：至少两条独立证据互相印证（如文件元数据 + 注册表项一致）。</summary>
    Verified = 2,

    /// <summary>可自动调用：存在确定的、非 GUI 的调用入口（CLI / API / 协议）。</summary>
    Invocable = 3,

    /// <summary>可完整控制：能以参数化方式驱动并确认结果（本版本尚未对任何真实工具达成）。</summary>
    Controllable = 4,
}

/// <summary>
/// 风险等级。按"做了会怎样"排序，Agent 调用前必须看这一项。
/// </summary>
public enum RiskLevel
{
    /// <summary>只读查询：读文件信息、读参数，不改任何状态。</summary>
    ReadOnly = 0,

    /// <summary>普通操作：启动程序、加载插件、执行无副作用命令。</summary>
    Normal = 1,

    /// <summary>可逆修改：改设置、挪文件，但能还原。</summary>
    Reversible = 2,

    /// <summary>不可逆操作：删除、覆盖、写坏工程文件。</summary>
    Irreversible = 3,

    /// <summary>外部网络操作：联网下载、上传。</summary>
    Network = 4,

    /// <summary>可能产生费用：调用付费 API、购买、订阅。</summary>
    Costly = 5,
}

/// <summary>调用方式：说明书里"怎么用它"的机器可读表达。</summary>
public enum InvocationKind
{
    /// <summary>没有已知的可编程入口（只能人点）。</summary>
    None = 0,

    /// <summary>命令行参数调用。</summary>
    CommandLine = 1,

    /// <summary>进程内 API / 程序集引用。</summary>
    Library = 2,

    /// <summary>本地 IPC（命名管道 / socket / 本地 JSON-RPC）。</summary>
    LocalProtocol = 3,

    /// <summary>HTTP / REST 本地或远端服务。</summary>
    HttpApi = 4,

    /// <summary>插件宿主接口（VST3 / VST2 宿主加载）。</summary>
    PluginHost = 5,

    /// <summary>GUI 自动化（窗口控件 / 模拟输入）。</summary>
    GuiAutomation = 6,

    /// <summary>文件接口（读目录、写文件、约定的交换格式）。</summary>
    FileInterface = 7,
}

/// <summary>
/// 自动化稳定性。下游据此决定"能不能进自动化流水线"。
/// 只写实测过的结论，没测过一律 Unknown。
/// </summary>
public enum AutomationStability
{
    /// <summary>没测过。</summary>
    Unknown = 0,

    /// <summary>实测可重复（多次调用结果一致、有稳定输出）。</summary>
    Stable = 1,

    /// <summary>能调但不稳（超时、输出格式飘、需要交互）。</summary>
    Unstable = 2,

    /// <summary>确认没有可自动化入口（纯 GUI）。</summary>
    Absent = 3,
}

/// <summary>工具位置：一个工具可以有多个安装位置（同版本重复安装、多盘副本）。</summary>
public sealed record ToolLocation
{
    /// <summary>绝对路径（文件或目录）。</summary>
    public required string Path { get; init; }

    /// <summary>该位置的形态：bundle / dll / exe / registry / directory / file。</summary>
    public required string Form { get; init; }

    /// <summary>本次扫描时是否真实存在。</summary>
    public bool Exists { get; init; }

    public long? SizeBytes { get; init; }

    /// <summary>发现该位置的证据来源，如 "vst3:standard-dir" / "registry:uninstall-hklm64"。</summary>
    public string? Source { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }
}

/// <summary>能力参数（"这个能力需要什么输入"）。</summary>
public sealed record ToolParameter
{
    public required string Name { get; init; }

    /// <summary>类型：string / int / float / bool / path / enum。</summary>
    public required string Type { get; init; }

    public bool Required { get; init; }

    public string? Description { get; init; }
}

/// <summary>
/// 一项能力。一个工具可以有多项能力，每项能力独立标注调用方式、验证等级和风险。
/// 这是"说明书"的核心单元：Agent 只依赖这里，不靠猜。
/// </summary>
public sealed record ToolCapability
{
    /// <summary>能力稳定标识，如 "scan" / "render" / "read-parameters"。</summary>
    public required string CapabilityId { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>能力类别：query / operation / automation。</summary>
    public required string Category { get; init; }

    public IReadOnlyList<ToolParameter> Inputs { get; init; } = [];

    /// <summary>输出类型描述，如 "audio/wav" / "json" / "selection"。</summary>
    public IReadOnlyList<string> Outputs { get; init; } = [];

    public InvocationKind Invocation { get; init; } = InvocationKind.None;

    /// <summary>具体调用串或入口（可为空：只描述"有入口"而不给具体命令）。</summary>
    public string? InvocationHint { get; init; }

    /// <summary>该能力当前验证到的等级。</summary>
    public VerificationLevel Level { get; init; } = VerificationLevel.Discovered;

    public RiskLevel Risk { get; init; } = RiskLevel.ReadOnly;

    /// <summary>已知限制：为什么现在还不能用、或者用起来有什么坑。</summary>
    public string? Limitation { get; init; }

    /// <summary>能做什么（结构化短句，供 Agent 直接匹配任务，不用去解析自然语言）。</summary>
    public IReadOnlyList<string> Supports { get; init; } = [];

    /// <summary>明确**不能**做什么。这一栏比 Supports 更重要——避免下游想当然。</summary>
    public IReadOnlyList<string> DoesNotSupport { get; init; } = [];

    /// <summary>调用前是否需要用户明确同意（不可逆/有费用/会启动窗口的一律 true）。</summary>
    public bool RequiresUserConfirmation { get; init; }

    /// <summary>是否需要人在场操作（例如必须先手动打开软件、手动点确认）。</summary>
    public bool RequiresHumanAction { get; init; }

    /// <summary>是否会联网或产生费用。</summary>
    public bool MayIncurCost { get; init; }

    /// <summary>外部依赖（运行时、宿主、驱动）。缺了就跑不起来的东西。</summary>
    public IReadOnlyList<string> ExternalDependencies { get; init; } = [];

    /// <summary>自动化稳定性：只写实测结论。</summary>
    public AutomationStability Stability { get; init; } = AutomationStability.Unknown;
}

/// <summary>
/// 统一能力说明书条目。既可给人读（Name/Description/Limitations），
/// 也可给 Agent 直接消费（Capabilities/Invocation/Risk/Level）。
/// </summary>
public sealed record ToolRecord
{
    /// <summary>
    /// 稳定身份。优先用与路径无关的证据（VST3 的 CID、注册表产品码），
    /// 其次才用规范化路径。移动/改名不换 ID，见 ADR-015。
    /// </summary>
    public required string ToolId { get; init; }

    public required string Name { get; init; }

    public required ToolKind Kind { get; init; }

    public string? Version { get; init; }

    public string? Vendor { get; init; }

    /// <summary>安装根目录（软件）或插件所在目录。</summary>
    public string? InstallPath { get; init; }

    /// <summary>可执行文件路径（软件 / CLI）或插件二进制路径。</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>一句话功能描述（面向普通用户）。</summary>
    public string? Description { get; init; }

    public IReadOnlyList<ToolLocation> Locations { get; init; } = [];

    public IReadOnlyList<ToolCapability> Capabilities { get; init; } = [];

    /// <summary>依赖项（运行时、宿主、驱动等）。</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>兼容性标注，如 "platform:windows-x64" / "format:vst3-3.7"。仅写有证据的项。</summary>
    public IReadOnlyList<string> Compatibility { get; init; } = [];

    public ToolState State { get; init; } = ToolState.Active;

    /// <summary>整体验证等级 = 已确认能力中的最高等级。</summary>
    public VerificationLevel Level { get; init; } = VerificationLevel.Discovered;

    /// <summary>整体风险 = 各项能力中的最高风险。</summary>
    public RiskLevel Risk { get; init; } = RiskLevel.ReadOnly;

    /// <summary>已知限制（为什么不能自动控制、缺什么）。</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public DateTimeOffset? FirstSeenAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }

    public DateTimeOffset? LastVerifiedAt { get; init; }

    /// <summary>最近一次验证的说明（做了什么、得到什么结论）。</summary>
    public string? LastVerificationNote { get; init; }

    /// <summary>机器可读证据：从哪发现的、原始元数据。</summary>
    public JsonObject? Evidence { get; init; }

    /// <summary>内容签名（插件二进制 SHA-256，前 16 字节十六进制）。用于识别同款插件的不同副本。</summary>
    public string? ContentSignature { get; init; }
}

/// <summary>发现请求。</summary>
public sealed record DiscoveryRequest
{
    /// <summary>只扫这些类型；为空表示扫全部。</summary>
    public IReadOnlyList<ToolKind> Kinds { get; init; } = [];

    /// <summary>是否做深度扫描（含预设/音源库/模型目录遍历，耗时更长）。</summary>
    public bool Deep { get; init; }

    /// <summary>
    /// 是否允许执行探测命令（如 `tool --version`）。
    /// 默认 false：Platform 不擅自运行本机程序。
    /// </summary>
    public bool AllowProcessProbe { get; init; }

    /// <summary>额外的扫描根目录（用于测试夹具与非常规安装位置）。</summary>
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];

    /// <summary>
    /// 只扫 ExtraRoots，忽略本机标准安装位置与注册表。
    /// 用途：用户把音源库/插件放在自定义盘符时做定向扫描，
    /// 以及验收测试要求"不依赖本机已装了什么"的可复现场景。
    /// </summary>
    public bool RootsOnly { get; init; }

    /// <summary>
    /// 增量扫描（默认 true）：目录自上次扫描后没有变化就跳过，直接复用库里的记录。
    /// 设为 false 强制全量——排查"为什么没发现"时用。
    /// </summary>
    public bool Incremental { get; init; } = true;

    /// <summary>额外指定的音源库根目录（一次性，不落库）。</summary>
    public IReadOnlyList<string> LibraryRoots { get; init; } = [];
}

/// <summary>发现结果汇总（一次扫描的账）。</summary>
public sealed record DiscoverySummary
{
    public required string RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public int TotalFound { get; init; }

    public int Added { get; init; }

    public int Updated { get; init; }

    public int Unchanged { get; init; }

    /// <summary>本次扫描确认已消失的条目数（状态置 Missing，不物理删除）。</summary>
    public int Missing { get; init; }

    /// <summary>身份没变、位置变了的条目数。</summary>
    public int Moved { get; init; }

    /// <summary>此前标为 Missing、本轮又出现的条目数（不算新增）。</summary>
    public int Restored { get; init; }

    /// <summary>本轮是否走了增量路径。</summary>
    public bool Incremental { get; init; }

    /// <summary>因目录签名未变化而跳过的扫描作用域（如 "vst3@C:\...\VST3"）。</summary>
    public IReadOnlyList<string> SkippedScopes { get; init; } = [];

    /// <summary>按类型统计。</summary>
    public IReadOnlyDictionary<string, int> ByKind { get; init; } = new Dictionary<string, int>();

    /// <summary>扫描过程中的非致命错误（某个目录无权限等），必须如实返回。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public long ElapsedMilliseconds { get; init; }
}

/// <summary>工具查询条件（ListTools）。</summary>
public sealed record ToolQuery
{
    public IReadOnlyList<ToolKind> Kinds { get; init; } = [];

    public IReadOnlyList<ToolState> States { get; init; } = [];

    /// <summary>最低验证等级（含）。</summary>
    public VerificationLevel? MinLevel { get; init; }

    /// <summary>只返回风险不高于该等级的条目。</summary>
    public RiskLevel? MaxRisk { get; init; }

    /// <summary>名称/厂商/路径模糊匹配（不区分大小写）。</summary>
    public string? Text { get; init; }

    public int Limit { get; init; } = 200;

    public int Offset { get; init; }
}

/// <summary>单个工具的验证结果。</summary>
public sealed record ToolVerificationResult
{
    public required string ToolId { get; init; }

    public required string Name { get; init; }

    public VerificationLevel PreviousLevel { get; init; }

    public VerificationLevel Level { get; init; }

    public ToolState State { get; init; }

    /// <summary>本次验证做了什么、得到什么结论。</summary>
    public required string Note { get; init; }

    /// <summary>等级或状态是否发生变化。</summary>
    public bool Changed { get; init; }
}

/// <summary>
/// 能力说明书整体导出（GetToolCatalog）。这是给 Library / Sound Designer
/// 一次性拉走用的文档，带 schema 版本，可以被缓存。
/// </summary>
public sealed record ToolCatalogDocument
{
    public required string SchemaVersion { get; init; }

    public required DateTimeOffset GeneratedAt { get; init; }

    public required string HostVersion { get; init; }

    public required string ProtocolVersion { get; init; }

    public required string MachineName { get; init; }

    /// <summary>本次导出包含的工具数。</summary>
    public required int ToolCount { get; init; }

    public IReadOnlyList<ToolRecord> Tools { get; init; } = [];

    /// <summary>导出时的能力统计（按类型 / 按验证等级）。</summary>
    public IReadOnlyDictionary<string, int> Statistics { get; init; } = new Dictionary<string, int>();

    /// <summary>本次导出已知的缺口说明（不掩盖未验证项）。</summary>
    public IReadOnlyList<string> Caveats { get; init; } = [];
}

// ---------------- 音源库根目录 ----------------

/// <summary>
/// 音源库根目录。用户加的、或自动探测出来的。
/// 一个根下面是若干库（或素材目录）；Platform 只认库，不索引里面的每一条声音。
/// </summary>
public sealed record LibraryRoot
{
    /// <summary>规范化绝对路径。</summary>
    public required string Path { get; init; }

    public string? Label { get; init; }

    /// <summary>来源：user（用户添加）/ auto（自动探测）。</summary>
    public required string Source { get; init; }

    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>最近一次扫描时是否可访问（外接盘没插时为 false，不删记录）。</summary>
    public bool IsAvailable { get; init; } = true;

    /// <summary>最近一次扫描发现的库/素材目录数量。</summary>
    public int DiscoveredCount { get; init; }
}

// ---------------- 扫描历史 ----------------

/// <summary>一次扫描里发生了什么变化。</summary>
public enum ScanChangeKind
{
    /// <summary>发现新工具。</summary>
    Added = 0,

    /// <summary>已知工具的版本/厂商/能力发生变化。</summary>
    Updated = 1,

    /// <summary>工具还在，但位置变了。</summary>
    Moved = 2,

    /// <summary>此前见过，本轮所有位置都不在。</summary>
    Missing = 3,

    /// <summary>此前标为 Missing，本轮又出现了。</summary>
    Restored = 4,
}

/// <summary>单条变化记录。</summary>
public sealed record ScanChange
{
    public required string RunId { get; init; }

    public required string ToolId { get; init; }

    public required string ToolName { get; init; }

    public required ScanChangeKind Kind { get; init; }

    public required DateTimeOffset At { get; init; }

    /// <summary>变化细节（旧版本→新版本、旧路径→新路径）。</summary>
    public string? Detail { get; init; }
}

/// <summary>一次扫描的概要（用于"最近几次扫描发生了什么"）。</summary>
public sealed record ScanRunInfo
{
    public required string RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public int TotalFound { get; init; }

    public int Added { get; init; }

    public int Updated { get; init; }

    public int Unchanged { get; init; }

    public int Missing { get; init; }

    public int Moved { get; init; }

    public bool Incremental { get; init; }

    /// <summary>因目录未变化而跳过的扫描作用域（scanner@root）。</summary>
    public IReadOnlyList<string> SkippedScopes { get; init; } = [];

    public long ElapsedMilliseconds { get; init; }

    public IReadOnlyList<ScanChange> Changes { get; init; } = [];
}

// ---------------- 插件探测上报（Audio Bus 协作） ----------------

/// <summary>插件加载结果。</summary>
public enum PluginLoadOutcome
{
    /// <summary>没试过。</summary>
    NotAttempted = 0,

    /// <summary>宿主成功实例化。</summary>
    Loaded = 1,

    /// <summary>宿主拒绝或加载失败。</summary>
    Failed = 2,

    /// <summary>加载时把宿主带崩了（这一类必须记住，别再试）。</summary>
    CrashedHost = 3,
}

/// <summary>
/// 插件探测结果上报。
///
/// 为什么由 Audio Bus 报、而不是 Platform 自己测：
/// Audio Bus 已经有隔离的插件子进程（插件崩了只死子进程）。
/// Platform 若在自己进程里 LoadLibrary + GetPluginFactory，一个坏插件就能把 Host 带走，
/// 而且 Platform 不该承载实时音频线程。所以：谁有能力安全测，谁来测，Platform 只记账。
/// </summary>
public sealed record PluginProbeReport
{
    /// <summary>上报方应用 ID，如 "wen.audio-bus"。</summary>
    public required string ReportedBy { get; init; }

    /// <summary>对应说明书里的 toolId（优先）；没有则用 Cid 匹配。</summary>
    public string? ToolId { get; init; }

    /// <summary>VST3 类 ID（没有 toolId 时用它匹配）。</summary>
    public string? Cid { get; init; }

    /// <summary>插件名（仅用于日志与人工核对）。</summary>
    public string? Name { get; init; }

    public required PluginLoadOutcome Load { get; init; }

    /// <summary>参数是否可枚举；null = 未测。</summary>
    public bool? ParametersReadable { get; init; }

    /// <summary>参数是否可写回；null = 未测。</summary>
    public bool? ParametersWritable { get; init; }

    /// <summary>是否能接收音频并输出处理结果；null = 未测。</summary>
    public bool? AudioProcessed { get; init; }

    /// <summary>是否能被自动化驱动（参数化控制并确认结果）；null = 未测。</summary>
    public bool? AutomationVerified { get; init; }

    /// <summary>实测备注（崩溃原因、失败码、耗时）。</summary>
    public string? Notes { get; init; }

    /// <summary>上报时间。</summary>
    public DateTimeOffset ReportedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>一次探测上报的处理结果。</summary>
public sealed record PluginProbeApplyResult
{
    public required bool Matched { get; init; }

    public string? ToolId { get; init; }

    public VerificationLevel PreviousLevel { get; init; }

    public VerificationLevel Level { get; init; }

    /// <summary>被提升的能力 ID 列表。</summary>
    public IReadOnlyList<string> RaisedCapabilities { get; init; } = [];

    public required string Note { get; init; }
}
```
