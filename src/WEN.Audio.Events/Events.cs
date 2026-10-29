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
/// 在线投递重试策略（ADR-014）。上限明确：不做无限重试，
/// 超过上限即落一条失败记录并交回由游标补拉保证的"至少一次"语义。
/// </summary>
public sealed class EventDeliveryOptions
{
    public static EventDeliveryOptions Default { get; } = new();

    /// <summary>单条事件对单个订阅者的最大投递次数（含首次）。</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>首次重试等待；之后按 2 倍递增。</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// 事件派发器：在线推送（至少一次语义的实时通道）+ 游标 ACK。
/// 真正的可靠性由持久化事件日志 + 游标恢复保证（ADR-007）。
/// v1.2 起增加：有限次退避重试 + 投递失败记录（ADR-014）。
/// </summary>
public sealed class EventDispatcher
{
    private readonly ConcurrentDictionary<string, EventSubscription> _subscriptions = new();
    private readonly PlatformDatabase _database;
    private readonly EventStore _eventStore = new();
    private readonly EventDeliveryOptions _delivery;

    public EventDispatcher(PlatformDatabase database, EventDeliveryOptions? delivery = null)
    {
        _database = database;
        _delivery = delivery ?? EventDeliveryOptions.Default;
    }

    public void Subscribe(string connectionId, EventSubscription subscription) =>
        _subscriptions[connectionId] = subscription;

    public void Unsubscribe(string connectionId) =>
        _subscriptions.TryRemove(connectionId, out _);

    public int SubscriptionCount => _subscriptions.Count;

    /// <summary>
    /// 推送给所有在线订阅者。失败按策略重试；重试仍失败则记录失败（不阻断调用方），
    /// 消费者重连后凭游标补拉即可拿到同一事件。
    /// </summary>
    public async Task PublishAsync(EventEnvelope envelope)
    {
        foreach (var sub in _subscriptions.Values.ToArray())
        {
            var (delivered, attempts, error) = await TryDeliverAsync(sub, envelope);

            if (delivered)
            {
                await TryClearFailureAsync(envelope.EventId, sub.ApplicationId);
                continue;
            }

            Console.Error.WriteLine(
                $"[Platform] Event {envelope.EventId} ({envelope.EventType}) undeliverable to " +
                $"'{sub.ApplicationId}' after {attempts} attempt(s): {error}");
            await TryRecordFailureAsync(envelope.EventId, sub.ApplicationId, attempts, error);
        }
    }

    private async Task<(bool Delivered, int Attempts, string Error)> TryDeliverAsync(
        EventSubscription sub, EventEnvelope envelope)
    {
        var attempts = Math.Max(1, _delivery.MaxAttempts);
        string error = "unknown";

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await sub.Deliver(envelope);
                return (true, attempt, string.Empty);
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                if (attempt == attempts)
                {
                    break;
                }

                var delay = TimeSpan.FromMilliseconds(Math.Min(
                    _delivery.MaxDelay.TotalMilliseconds,
                    _delivery.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1)));
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay);
                }
            }
        }

        return (false, attempts, error);
    }

    private async Task TryRecordFailureAsync(string eventId, string applicationId, int attempts, string error)
    {
        try
        {
            await _database.WriteAsync(ctx =>
                _eventStore.UpsertDeliveryFailureAsync(ctx, eventId, applicationId, attempts, error));
        }
        catch (Exception ex)
        {
            // 记录失败本身不能反过来影响业务调用；事件仍在日志里，游标补拉兜底。
            Console.Error.WriteLine($"[Platform] Failed to record delivery failure for {eventId}: {ex.Message}");
        }
    }

    private async Task TryClearFailureAsync(string eventId, string applicationId)
    {
        try
        {
            await _database.WriteAsync(ctx =>
                _eventStore.ClearDeliveryFailureAsync(ctx, eventId, applicationId));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Platform] Failed to clear delivery failure for {eventId}: {ex.Message}");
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
