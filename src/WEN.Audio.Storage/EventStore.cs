using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>
/// 事件存储：追加式日志（Sequence 单调递增）+ 消费者游标 + 幂等键。
/// 投影与事件在同一事务内提交（由调用方组合），崩溃后可从 events 重建。
/// </summary>
public sealed class EventStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    /// <summary>追加事件并分配 Sequence。同一事务内完成。</summary>
    public async Task<EventEnvelope> AppendAsync(WriteContext ctx, EventEnvelope envelope)
    {
        var document = envelope with { Sequence = 0 };
        var docText = JsonSerializer.Serialize(document, Json);
        var payloadText = envelope.Payload.ToJsonString();

        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO events (event_id, type, schema_version, source_app, asset_id, content_id,
                                operation_id, task_id, occurred_at, payload, correlation_id,
                                causation_id, idempotency_key, document)
            VALUES ($event_id, $type, $schema_version, $source_app, $asset_id, $content_id,
                    $operation_id, $task_id, $occurred_at, $payload, $correlation_id,
                    $causation_id, $idempotency_key, $document);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$event_id", envelope.EventId);
        cmd.Parameters.AddWithValue("$type", envelope.EventType.ToString());
        cmd.Parameters.AddWithValue("$schema_version", envelope.SchemaVersion);
        cmd.Parameters.AddWithValue("$source_app", envelope.SourceApplicationId);
        cmd.Parameters.AddWithValue("$asset_id", (object?)envelope.AssetId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$content_id", (object?)envelope.ContentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$operation_id", (object?)envelope.OperationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$task_id", (object?)envelope.TaskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$occurred_at", envelope.OccurAtText());
        cmd.Parameters.AddWithValue("$payload", payloadText);
        cmd.Parameters.AddWithValue("$correlation_id", (object?)envelope.CorrelationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$causation_id", (object?)envelope.CausationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$idempotency_key", envelope.IdempotencyKey);
        cmd.Parameters.AddWithValue("$document", docText);

        var sequence = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        return envelope with { Sequence = sequence };
    }

    /// <summary>幂等检查：键已存在返回 true（调用方应返回既有结果而非重复执行）。</summary>
    public async Task<bool> IdempotencyKeyExistsAsync(WriteContext ctx, string key)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = "SELECT 1 FROM idempotency_keys WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    /// <summary>
    /// 按应用 + 事件幂等键读取既有事件（通用事件重复发布时返回原事件，不重复追加）。
    /// 幂等键按应用隔离，避免不同应用使用相同业务键时互相串事件。
    /// </summary>
    public async Task<EventEnvelope?> GetByIdempotencyKeyAsync(
        SqliteConnection connection, string sourceApplicationId, string key,
        SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT sequence, document FROM events
            WHERE source_app = $app AND idempotency_key = $k
            ORDER BY sequence
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$app", sourceApplicationId);
        cmd.Parameters.AddWithValue("$k", key);
        using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        var envelope = JsonSerializer.Deserialize<EventEnvelope>(reader.GetString(1), Json);
        return envelope is null ? null : envelope with { Sequence = reader.GetInt64(0) };
    }

    public async Task RecordIdempotencyKeyAsync(WriteContext ctx, string key, string kind, string? result = null)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT OR IGNORE INTO idempotency_keys (key, kind, created_at, result)
            VALUES ($k, $kind, $t, $r)
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$r", (object?)result ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<string?> GetIdempotencyResultAsync(SqliteConnection connection, string key)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT result FROM idempotency_keys WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        var result = await cmd.ExecuteScalarAsync();
        return result as string;
    }

    /// <summary>按 Sequence 读取（> afterSequence）。</summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadAfterAsync(
        SqliteConnection connection, long afterSequence, int limit = 500)
    {
        var result = new List<EventEnvelope>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT sequence, document FROM events
            WHERE sequence > $after
            ORDER BY sequence
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$after", afterSequence);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var doc = reader.GetString(1);
            var envelope = JsonSerializer.Deserialize<EventEnvelope>(doc, Json);
            if (envelope is not null)
            {
                result.Add(envelope with { Sequence = reader.GetInt64(0) });
            }
        }

        return result;
    }

    public async Task<long> GetConsumerCursorAsync(SqliteConnection connection, string applicationId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT sequence FROM consumer_cursors WHERE application_id = $a";
        cmd.Parameters.AddWithValue("$a", applicationId);
        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? 0 : Convert.ToInt64(value);
    }

    public async Task SetConsumerCursorAsync(WriteContext ctx, string applicationId, long sequence)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO consumer_cursors (application_id, sequence, updated_at)
            VALUES ($a, $s, $t)
            ON CONFLICT(application_id) DO UPDATE SET sequence = excluded.sequence, updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$a", applicationId);
        cmd.Parameters.AddWithValue("$s", sequence);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>消费者视角：其后未 ACK 的事件（至少一次投递）。</summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadForConsumerAsync(
        SqliteConnection connection, string applicationId, int limit = 500)
    {
        var cursor = await GetConsumerCursorAsync(connection, applicationId);
        return await ReadAfterAsync(connection, cursor, limit);
    }

    public async Task<long> GetMaxSequenceAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(sequence), 0) FROM events";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    /// <summary>查找某个 CausationId 链上是否已存在本事件（LoopGuard 持久判据）。</summary>
    public async Task<bool> EventExistsAsync(SqliteConnection connection, string eventId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM events WHERE event_id = $e";
        cmd.Parameters.AddWithValue("$e", eventId);
        return await cmd.ExecuteScalarAsync() is not null;
    }
}

internal static class EventEnvelopeStorageExtensions
{
    public static string OccurAtText(this EventEnvelope envelope) => PlatformClock.Format(envelope.OccurredAt);
}
