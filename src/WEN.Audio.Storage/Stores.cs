using System.Text.Json;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>任务存储（TaskRecord JSON + 索引列）。</summary>
public sealed class TaskStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    public async Task InsertAsync(WriteContext ctx, TaskRecord task)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO tasks (task_id, type, source_app, target_app, status, created_at, updated_at, completed_at, document)
            VALUES ($id, $type, $src, $tgt, $status, $c, $u, $done, $doc)
            """;
        BindTask(cmd, task);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateAsync(WriteContext ctx, TaskRecord task)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            UPDATE tasks SET status = $status, updated_at = $u, completed_at = $done, document = $doc
            WHERE task_id = $id
            """;
        cmd.Parameters.AddWithValue("$id", task.TaskId);
        cmd.Parameters.AddWithValue("$status", (int)task.Status);
        cmd.Parameters.AddWithValue("$u", PlatformClock.Format(task.UpdatedAt));
        cmd.Parameters.AddWithValue("$done", (object?)task.CompletedAt is null ? DBNull.Value : PlatformClock.Format(task.CompletedAt.Value));
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(task, Json));
        await cmd.ExecuteNonQueryAsync();
    }

    private static void BindTask(SqliteCommand cmd, TaskRecord task)
    {
        cmd.Parameters.AddWithValue("$id", task.TaskId);
        cmd.Parameters.AddWithValue("$type", (int)task.Type);
        cmd.Parameters.AddWithValue("$src", task.SourceApplicationId);
        cmd.Parameters.AddWithValue("$tgt", task.TargetApplicationId);
        cmd.Parameters.AddWithValue("$status", (int)task.Status);
        cmd.Parameters.AddWithValue("$c", PlatformClock.Format(task.CreatedAt));
        cmd.Parameters.AddWithValue("$u", PlatformClock.Format(task.UpdatedAt));
        cmd.Parameters.AddWithValue("$done", (object?)task.CompletedAt is null ? DBNull.Value : PlatformClock.Format(task.CompletedAt.Value));
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(task, Json));
    }

    public async Task<TaskRecord?> GetAsync(SqliteConnection connection, string taskId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT document FROM tasks WHERE task_id = $id";
        cmd.Parameters.AddWithValue("$id", taskId);
        var doc = await cmd.ExecuteScalarAsync() as string;
        return doc is null ? null : JsonSerializer.Deserialize<TaskRecord>(doc, Json);
    }

    /// <summary>待接手任务：状态为 Created/Pending 且目标应用匹配。</summary>
    public async Task<IReadOnlyList<TaskRecord>> ListPendingAsync(SqliteConnection connection, string targetApplicationId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT document FROM tasks
            WHERE target_app = $tgt AND status IN ($created, $pending)
            ORDER BY created_at ASC
            """;
        cmd.Parameters.AddWithValue("$tgt", targetApplicationId);
        cmd.Parameters.AddWithValue("$created", (int)WEN.Audio.Contracts.TaskStatus.Created);
        cmd.Parameters.AddWithValue("$pending", (int)WEN.Audio.Contracts.TaskStatus.Pending);
        return await ReadAllAsync(cmd);
    }

    /// <summary>查询某应用作为来源的任务（用于结果追踪）。</summary>
    public async Task<IReadOnlyList<TaskRecord>> ListBySourceAsync(SqliteConnection connection, string sourceApplicationId, int limit = 200)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT document FROM tasks WHERE source_app = $src ORDER BY created_at DESC LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$src", sourceApplicationId);
        cmd.Parameters.AddWithValue("$limit", limit);
        return await ReadAllAsync(cmd);
    }

    private static async Task<IReadOnlyList<TaskRecord>> ReadAllAsync(SqliteCommand cmd)
    {
        var result = new List<TaskRecord>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var task = JsonSerializer.Deserialize<TaskRecord>(reader.GetString(0), Json);
            if (task is not null)
            {
                result.Add(task);
            }
        }

        return result;
    }
}

/// <summary>操作记录存储。</summary>
public sealed class OperationStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    public async Task InsertAsync(WriteContext ctx, OperationRecord op)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO operations (operation_id, type, source_app, status, started_at, completed_at, task_id, batch_id, document)
            VALUES ($id, $type, $src, $status, $start, $done, $task, $batch, $doc)
            """;
        cmd.Parameters.AddWithValue("$id", op.OperationId);
        cmd.Parameters.AddWithValue("$type", (int)op.Type);
        cmd.Parameters.AddWithValue("$src", op.SourceApplicationId);
        cmd.Parameters.AddWithValue("$status", (int)op.Status);
        cmd.Parameters.AddWithValue("$start", PlatformClock.Format(op.StartedAt));
        cmd.Parameters.AddWithValue("$done", (object?)op.CompletedAt is null ? DBNull.Value : PlatformClock.Format(op.CompletedAt.Value));
        cmd.Parameters.AddWithValue("$task", (object?)op.TaskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$batch", (object?)op.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(op, Json));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateAsync(WriteContext ctx, OperationRecord op)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO operations (operation_id, type, source_app, status, started_at, completed_at, task_id, batch_id, document)
            VALUES ($id, $type, $src, $status, $start, $done, $task, $batch, $doc)
            ON CONFLICT(operation_id) DO UPDATE SET
                status = excluded.status,
                completed_at = excluded.completed_at,
                document = excluded.document
            """;
        BindOperation(cmd, op);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<OperationRecord?> GetAsync(SqliteConnection connection, string operationId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT document FROM operations WHERE operation_id = $id";
        cmd.Parameters.AddWithValue("$id", operationId);
        var doc = await cmd.ExecuteScalarAsync() as string;
        return doc is null ? null : JsonSerializer.Deserialize<OperationRecord>(doc, Json);
    }

    private static void BindOperation(SqliteCommand cmd, OperationRecord op)
    {
        cmd.Parameters.AddWithValue("$id", op.OperationId);
        cmd.Parameters.AddWithValue("$type", (int)op.Type);
        cmd.Parameters.AddWithValue("$src", op.SourceApplicationId);
        cmd.Parameters.AddWithValue("$status", (int)op.Status);
        cmd.Parameters.AddWithValue("$start", PlatformClock.Format(op.StartedAt));
        cmd.Parameters.AddWithValue("$done", (object?)op.CompletedAt is null ? DBNull.Value : PlatformClock.Format(op.CompletedAt.Value));
        cmd.Parameters.AddWithValue("$task", (object?)op.TaskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$batch", (object?)op.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(op, Json));
    }
}

/// <summary>应用注册表（持久化：重启后能力声明仍可查）。</summary>
public sealed class ApplicationStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    public async Task UpsertRegistrationAsync(WriteContext ctx, ApplicationRegistration registration)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO applications (application_id, display_name, version, kind, capabilities, document, registered_at, last_seen)
            VALUES ($id, $name, $ver, $kind, $caps, $doc, $t, $t)
            ON CONFLICT(application_id) DO UPDATE SET
                display_name = excluded.display_name,
                version = excluded.version,
                kind = excluded.kind,
                capabilities = excluded.capabilities,
                document = excluded.document,
                last_seen = excluded.last_seen
            """;
        cmd.Parameters.AddWithValue("$id", registration.ApplicationId);
        cmd.Parameters.AddWithValue("$name", registration.DisplayName);
        cmd.Parameters.AddWithValue("$ver", registration.Version);
        cmd.Parameters.AddWithValue("$kind", (int)registration.Kind);
        cmd.Parameters.AddWithValue("$caps", JsonSerializer.Serialize(registration.Capabilities, Json));
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(registration, Json));
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task TouchAsync(WriteContext ctx, string applicationId)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            UPDATE applications SET last_seen = $t WHERE application_id = $a
            """;
        cmd.Parameters.AddWithValue("$a", applicationId);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<ApplicationCapabilities>> ListAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT application_id, display_name, version, kind, capabilities, document
            FROM applications ORDER BY application_id
            """;
        var result = new List<ApplicationCapabilities>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(ReadDescriptor(reader));
        }

        return result;
    }

    public async Task<ApplicationCapabilities?> GetAsync(SqliteConnection connection, string applicationId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT application_id, display_name, version, kind, capabilities, document
            FROM applications WHERE application_id = $a
            """;
        cmd.Parameters.AddWithValue("$a", applicationId);
        using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return ReadDescriptor(reader);
    }

    private static ApplicationCapabilities ReadDescriptor(SqliteDataReader reader)
    {
        var applicationId = reader.GetString(0);
        var displayName = reader.GetString(1);
        var version = reader.GetString(2);
        var kind = (ApplicationKind)reader.GetInt32(3);
        var capabilitiesJson = reader.GetString(4);
        var document = reader.IsDBNull(5) ? null : reader.GetString(5);

        if (!string.IsNullOrWhiteSpace(document))
        {
            try
            {
                var registration = JsonSerializer.Deserialize<ApplicationRegistration>(document, Json);
                if (registration is not null)
                {
                    return new ApplicationCapabilities
                    {
                        ApplicationId = registration.ApplicationId,
                        DisplayName = registration.DisplayName,
                        Version = registration.Version,
                        Kind = registration.Kind,
                        Capabilities = registration.Capabilities,
                        ProtocolVersion = registration.ProtocolVersion,
                        Domains = registration.Domains,
                        CapabilityDeclarations = registration.CapabilityDeclarations,
                    };
                }
            }
            catch (JsonException)
            {
                // 旧/损坏文档不得让整个应用列表不可用；回退到 v1.0 列。
            }
        }

        var caps = JsonSerializer.Deserialize<List<Capability>>(capabilitiesJson, Json) ?? [];
        return new ApplicationCapabilities
        {
            ApplicationId = applicationId,
            DisplayName = displayName,
            Version = version,
            Kind = kind,
            Capabilities = caps,
        };
    }
}
