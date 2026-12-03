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
            Methods.SetAssetFileState => await HandleSetAssetFileStateAsync(session, request, ct),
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
            // v1.4 WEN 音频生态（只读）
            Methods.GetEcosystemSnapshot => Node(await _services.GetEcosystemSnapshotAsync(ct)),
            Methods.ListProducts => Node(_services.ListProducts()),
            Methods.GetProductManifest => Node(_services.GetProductManifest(
                request.Params?["productId"]?.Str() ?? throw PlatformException.Param("productId required"))),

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

    private async Task<JsonNode> HandleSetAssetFileStateAsync(
        ApplicationSession session, JsonRpcRequest request, CancellationToken ct)
    {
        var payload = Deserialize<AssetFileStateRequest>(request.Params);
        var updated = await _services.SetAssetFileStateAsync(
            session.ApplicationId, payload.FileId, payload.State, ct);
        return Node(updated);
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
