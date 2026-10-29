using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace WEN.Audio.Events;

/// <summary>事件工厂：填充协议要求的信封字段。</summary>
public static class EventFactory
{
    public static EventEnvelope Create(
        EventType type,
        string sourceApplicationId,
        JsonObject payload,
        AssetId? assetId = null,
        string? contentId = null,
        string? operationId = null,
        string? taskId = null,
        string? correlationId = null,
        string? causationId = null,
        string? idempotencyKey = null,
        string? domain = null,
        string? eventName = null,
        PlatformObjectRef? subject = null,
        IReadOnlyList<PlatformObjectRef>? objects = null,
        string? schemaVersion = null)
    {
        return new EventEnvelope
        {
            EventId = EventId.New().ToString(),
            EventType = type,
            Domain = domain,
            EventName = eventName,
            Subject = subject,
            Objects = objects,
            SchemaVersion = schemaVersion ?? SchemaVersions.EventSchema,
            SourceApplicationId = sourceApplicationId,
            AssetId = assetId,
            ContentId = contentId,
            OperationId = operationId,
            TaskId = taskId,
            CorrelationId = correlationId,
            CausationId = causationId,
            IdempotencyKey = idempotencyKey ?? $"{sourceApplicationId}:{Guid.CreateVersion7():N}",
            Payload = payload,
        };
    }
}

/// <summary>
/// 防事件循环（ADR-007 §5）：跟踪因果链签名，链上重复签名即判定循环并拒绝。
/// 场景：Library 重命名 → Cleaner 回写 AssetIndexed → Library 不得再次触发重命名。
/// </summary>
public sealed class LoopGuard
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _chains = new();

    /// <summary>返回 false 表示拒绝（检测到循环）。</summary>
    public bool Allow(EventEnvelope envelope)
    {
        var subject = envelope.Subject?.Id ?? envelope.AssetId?.Value ?? "-";
        var eventName = envelope.EventName ?? envelope.EventType.ToString();
        var signature = $"{envelope.SourceApplicationId}|{eventName}|{subject}";

        HashSet<string> chain;
        if (string.IsNullOrEmpty(envelope.CausationId))
        {
            // 新链：根事件
            chain = new HashSet<string>(StringComparer.Ordinal) { signature };
            _chains[envelope.EventId] = chain;
            return true;
        }

        if (!_chains.TryGetValue(envelope.CausationId, out var parent))
        {
            // 因果方未知（Host 重启/历史事件）：视为新链起点
            chain = new HashSet<string>(StringComparer.Ordinal) { signature };
            _chains[envelope.EventId] = chain;
            return true;
        }

        if (parent.Contains(signature))
        {
            return false;
        }

        chain = new HashSet<string>(parent, StringComparer.Ordinal) { signature };
        _chains[envelope.EventId] = chain;
        return true;
    }

    public int TrackedChains => _chains.Count;
}

/// <summary>消费者订阅：交付回调由 Protocol 连接提供。</summary>
public sealed class EventSubscription
{
    public required string ApplicationId { get; init; }
    public required Func<EventEnvelope, Task> Deliver { get; init; }
}

/// <summary>
/// 事件派发器：在线推送（至少一次语义的实时通道）+ 游标 ACK。
/// 真正的可靠性由持久化事件日志 + 游标恢复保证（ADR-007）。
/// </summary>
public sealed class EventDispatcher
{
    private readonly ConcurrentDictionary<string, EventSubscription> _subscriptions = new();
    private readonly PlatformDatabase _database;
    private readonly EventStore _eventStore = new();

    public EventDispatcher(PlatformDatabase database)
    {
        _database = database;
    }

    public void Subscribe(string connectionId, EventSubscription subscription) =>
        _subscriptions[connectionId] = subscription;

    public void Unsubscribe(string connectionId) =>
        _subscriptions.TryRemove(connectionId, out _);

    public int SubscriptionCount => _subscriptions.Count;

    /// <summary>推送给所有在线订阅者。推送失败不阻断调用方（消费者可凭游标补拉）。</summary>
    public async Task PublishAsync(EventEnvelope envelope)
    {
        var payload = JsonSerializer.Serialize(new JsonRpcNotification
        {
            Method = NotificationMethods.PlatformEvent,
            Params = JsonNode.Parse(JsonSerializer.Serialize(envelope, JsonDefaults.Wire))!.AsObject(),
        }, JsonDefaults.Wire);

        foreach (var sub in _subscriptions.Values.ToArray())
        {
            try
            {
                await sub.Deliver(envelope);
            }
            catch
            {
                // 设计决策：在线投递失败不重试、不阻断；消费者重连后按游标补拉（至少一次）。
            }
        }
    }

    /// <summary>记录消费者 ACK（累积确认到 sequence）。</summary>
    public async Task AcknowledgeAsync(string applicationId, long sequence, CancellationToken ct = default)
    {
        await _database.WriteAsync(async ctx =>
        {
            var current = await _eventStore.GetConsumerCursorAsync(ctx.Connection, applicationId);
            if (sequence > current)
            {
                await _eventStore.SetConsumerCursorAsync(ctx, applicationId, sequence);
            }
        }, ct);
    }

    public async Task<long> GetCursorAsync(string applicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _eventStore.GetConsumerCursorAsync(conn, applicationId), ct);

    public async Task<IReadOnlyList<EventEnvelope>> GetMissedAsync(
        string applicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _eventStore.ReadForConsumerAsync(conn, applicationId));

    /// <summary>统计全部应用未 ACK 的事件总数（Host 空闲判定用）。</summary>
    public async Task<long> GetMissedAllAsync(SqliteConnection connection)
    {
        var max = await _eventStore.GetMaxSequenceAsync(connection);
        var apps = new List<string>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT application_id FROM applications";
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                apps.Add(reader.GetString(0));
            }
        }

        long missed = 0;
        foreach (var app in apps)
        {
            missed += max - await _eventStore.GetConsumerCursorAsync(connection, app);
        }

        return missed;
    }
}
