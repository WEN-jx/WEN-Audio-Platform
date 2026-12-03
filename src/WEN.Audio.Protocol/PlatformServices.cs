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

    // ---------------- WEN 音频生态（v1.4，只读） ----------------

    /// <summary>
    /// 生态快照：自有产品 + 双流关系 + 外部工具汇总。
    /// </summary>
    /// <remarks>
    /// 运行状态由"静态登记 + 当前在线会话"合并得出，因此不要求四个产品同时启动。
    /// 外部工具部分只给数量和按类型的计数——罗列路径既没必要，也会把本机信息暴露给所有注册方。
    /// </remarks>
    public async Task<EcosystemSnapshot> GetEcosystemSnapshotAsync(CancellationToken ct = default)
    {
        var onlineIds = _registry.ActiveSessions.Select(s => s.ApplicationId).ToList();
        var tools = await Capabilities.ListAsync(new ToolQuery { Limit = 5000 }, ct);
        return EcosystemRegistry.BuildSnapshot(onlineIds, tools, _database.Options.DataDirectory);
    }

    public IReadOnlyList<ProductManifest> ListProducts()
    {
        var onlineIds = _registry.ActiveSessions.Select(s => s.ApplicationId).ToList();
        return EcosystemRegistry.BuildProducts(onlineIds, _database.Options.DataDirectory);
    }

    public ProductManifest GetProductManifest(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
        {
            throw PlatformException.Param("productId required");
        }

        return ListProducts().FirstOrDefault(p =>
                   string.Equals(p.ProductId, productId.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? throw PlatformException.ProductNotFound(productId);
    }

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
        Methods.BindAssetFile, Methods.MoveAssetFile, Methods.SetAssetFileState, Methods.ListAssetFiles,
        Methods.GetAssetFileByPath, Methods.GetDeliveryFailures,
        Methods.DiscoverTools, Methods.ListTools, Methods.GetTool, Methods.VerifyTools, Methods.GetToolCatalog,
        Methods.GetScanHistory, Methods.ListLibraryRoots, Methods.AddLibraryRoot, Methods.RemoveLibraryRoot,
        Methods.ReportPluginProbe,
        Methods.GetEcosystemSnapshot, Methods.ListProducts, Methods.GetProductManifest,
    ];
}
