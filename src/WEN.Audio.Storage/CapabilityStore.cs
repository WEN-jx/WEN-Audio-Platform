using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>
/// 本机能力说明书存储（ADR-015）。
///
/// 不变量：
/// 1. ToolId 一旦分配就跟着对象走：重装到别的目录、换个盘，ID 不变（路径只进 tool_locations）；
/// 2. 扫描发现的"消失"不物理删除，只把 state 改成 Missing——盘没插、临时卸载都会误判，
///    删了就没法解释"这个工具去哪了"；
/// 3. 每次验证都往 tool_verifications 追加一行，验证历史可追溯，不覆盖。
/// </summary>
public sealed class CapabilityStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    // ---------------- 写入 ----------------

    public async Task UpsertAsync(WriteContext ctx, ToolRecord tool)
    {
        var exists = await ExistsAsync(ctx.Connection, tool.ToolId, ctx.Transaction);

        using (var cmd = ctx.Connection.CreateCommand())
        {
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = exists
                ? """
                  UPDATE tools SET kind = $kind, name = $name, version = $ver, vendor = $vendor,
                      install_path = $ipath, executable_path = $epath, state = $state, level = $level,
                      risk = $risk, content_signature = $sig, last_seen_at = $seen,
                      last_verified_at = $verified, document = $doc
                  WHERE tool_id = $id
                  """
                : """
                  INSERT INTO tools (tool_id, kind, name, version, vendor, install_path, executable_path,
                      state, level, risk, content_signature, first_seen_at, last_seen_at, last_verified_at, document)
                  VALUES ($id, $kind, $name, $ver, $vendor, $ipath, $epath, $state, $level, $risk, $sig, $first, $seen, $verified, $doc)
                  """;

            cmd.Parameters.AddWithValue("$id", tool.ToolId);
            cmd.Parameters.AddWithValue("$kind", (int)tool.Kind);
            cmd.Parameters.AddWithValue("$name", tool.Name);
            cmd.Parameters.AddWithValue("$ver", (object?)tool.Version ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$vendor", (object?)tool.Vendor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ipath", (object?)tool.InstallPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$epath", (object?)tool.ExecutablePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$state", (int)tool.State);
            cmd.Parameters.AddWithValue("$level", (int)tool.Level);
            cmd.Parameters.AddWithValue("$risk", (int)tool.Risk);
            cmd.Parameters.AddWithValue("$sig", (object?)tool.ContentSignature ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$seen", PlatformClock.Format(tool.LastSeenAt ?? DateTimeOffset.UtcNow));
            cmd.Parameters.AddWithValue("$verified",
                (object?)tool.LastVerifiedAt is null ? DBNull.Value : PlatformClock.Format(tool.LastVerifiedAt.Value));
            cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(tool, Json));

            if (!exists)
            {
                cmd.Parameters.AddWithValue("$first", PlatformClock.Format(tool.FirstSeenAt ?? DateTimeOffset.UtcNow));
            }

            await cmd.ExecuteNonQueryAsync();
        }

        await ReplaceChildrenAsync(ctx, tool);
    }

    /// <summary>
    /// 位置与能力是"整体替换"语义：一次扫描给出的是该工具当前事实的全集，
    /// 增量合并会让"插件里少了一个能力"这种变化永远显示不出来。
    /// </summary>
    private static async Task ReplaceChildrenAsync(WriteContext ctx, ToolRecord tool)
    {
        using (var del = ctx.Connection.CreateCommand())
        {
            del.Transaction = ctx.Transaction;
            del.CommandText = "DELETE FROM tool_locations WHERE tool_id = $id; DELETE FROM tool_capabilities WHERE tool_id = $id;";
            del.Parameters.AddWithValue("$id", tool.ToolId);
            await del.ExecuteNonQueryAsync();
        }

        foreach (var location in tool.Locations)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT INTO tool_locations (tool_id, path, form, exists_flag, size_bytes, source, last_seen_at)
                VALUES ($id, $path, $form, $exists, $size, $source, $seen)
                """;
            cmd.Parameters.AddWithValue("$id", tool.ToolId);
            cmd.Parameters.AddWithValue("$path", location.Path);
            cmd.Parameters.AddWithValue("$form", location.Form);
            cmd.Parameters.AddWithValue("$exists", location.Exists ? 1 : 0);
            cmd.Parameters.AddWithValue("$size", (object?)location.SizeBytes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$source", (object?)location.Source ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$seen",
                (object?)location.LastSeenAt is null ? DBNull.Value : PlatformClock.Format(location.LastSeenAt.Value));
            await cmd.ExecuteNonQueryAsync();
        }

        foreach (var capability in tool.Capabilities)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT INTO tool_capabilities (tool_id, capability_id, name, invocation, level, risk)
                VALUES ($id, $cap, $name, $inv, $level, $risk)
                """;
            cmd.Parameters.AddWithValue("$id", tool.ToolId);
            cmd.Parameters.AddWithValue("$cap", capability.CapabilityId);
            cmd.Parameters.AddWithValue("$name", capability.Name);
            cmd.Parameters.AddWithValue("$inv", (int)capability.Invocation);
            cmd.Parameters.AddWithValue("$level", (int)capability.Level);
            cmd.Parameters.AddWithValue("$risk", (int)capability.Risk);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    /// <summary>标记消失：只改状态，保留行与历史（"这个工具以前在过"仍是事实）。</summary>
    public async Task MarkMissingAsync(WriteContext ctx, IReadOnlyCollection<string> toolIds)
    {
        foreach (var id in toolIds)
        {
            var existing = await LoadOneAsync(ctx.Connection, id, ctx.Transaction);
            if (existing is null || existing.State == ToolState.Missing)
            {
                continue;
            }

            var updated = existing with
            {
                State = ToolState.Missing,
                Locations = existing.Locations.Select(l => l with { Exists = false }).ToList(),
            };

            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "UPDATE tools SET state = $state, document = $doc WHERE tool_id = $id";
            cmd.Parameters.AddWithValue("$state", (int)ToolState.Missing);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(updated, Json));
            await cmd.ExecuteNonQueryAsync();
        }
    }

    /// <summary>追加一次验证记录（不覆盖历史）。</summary>
    public async Task AppendVerificationAsync(
        WriteContext ctx, string toolId, VerificationLevel level, string note, JsonObject? evidence = null)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO tool_verifications (tool_id, verified_at, level, note, evidence)
            VALUES ($id, $at, $level, $note, $evidence)
            """;
        cmd.Parameters.AddWithValue("$id", toolId);
        cmd.Parameters.AddWithValue("$at", PlatformClock.Format(DateTimeOffset.UtcNow));
        cmd.Parameters.AddWithValue("$level", (int)level);
        cmd.Parameters.AddWithValue("$note", note);
        cmd.Parameters.AddWithValue("$evidence", (object?)evidence?.ToJsonString() ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task RecordRunAsync(WriteContext ctx, DiscoverySummary summary)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO discovery_runs (run_id, started_at, completed_at, total_found, added, updated,
                unchanged, missing, elapsed_ms, errors, document)
            VALUES ($id, $start, $end, $total, $added, $updated, $unchanged, $missing, $ms, $errors, $doc)
            """;
        cmd.Parameters.AddWithValue("$id", summary.RunId);
        cmd.Parameters.AddWithValue("$start", PlatformClock.Format(summary.StartedAt));
        cmd.Parameters.AddWithValue("$end", PlatformClock.Format(summary.CompletedAt));
        cmd.Parameters.AddWithValue("$total", summary.TotalFound);
        cmd.Parameters.AddWithValue("$added", summary.Added);
        cmd.Parameters.AddWithValue("$updated", summary.Updated);
        cmd.Parameters.AddWithValue("$unchanged", summary.Unchanged);
        cmd.Parameters.AddWithValue("$missing", summary.Missing);
        cmd.Parameters.AddWithValue("$ms", summary.ElapsedMilliseconds);
        cmd.Parameters.AddWithValue("$errors", JsonSerializer.Serialize(summary.Errors, Json));
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(summary, Json));
        await cmd.ExecuteNonQueryAsync();
    }

    // ---------------- 读取 ----------------

    public async Task<ToolRecord?> GetAsync(SqliteConnection connection, string toolId) =>
        await LoadOneAsync(connection, toolId, null);

    public async Task<IReadOnlyList<ToolRecord>> LoadAllAsync(SqliteConnection connection)
    {
        var result = new List<ToolRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT document FROM tools ORDER BY name COLLATE NOCASE";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (JsonSerializer.Deserialize<ToolRecord>(reader.GetString(0), Json) is { } tool)
            {
                result.Add(tool);
            }
        }

        return result;
    }

    /// <summary>
    /// 查询。筛选在 SQL 层做（避免把上万条插件全读进内存再过滤），
    /// 但文本匹配用 LIKE 而非全文索引——与 assets 的检索保持同一取舍，见 implementation-status。
    /// </summary>
    public async Task<IReadOnlyList<ToolRecord>> QueryAsync(SqliteConnection connection, ToolQuery query)
    {
        var sql = new System.Text.StringBuilder("SELECT document FROM tools WHERE 1=1");
        var parameters = new List<(string Name, object Value)>();

        if (query.Kinds.Count > 0)
        {
            sql.Append($" AND kind IN ({string.Join(",", query.Kinds.Select((_, i) => $"$k{i}"))})");
            parameters.AddRange(query.Kinds.Select((kind, i) => ($"$k{i}", (object)(int)kind)));
        }

        if (query.States.Count > 0)
        {
            sql.Append($" AND state IN ({string.Join(",", query.States.Select((_, i) => $"$s{i}"))})");
            parameters.AddRange(query.States.Select((state, i) => ($"$s{i}", (object)(int)state)));
        }

        if (query.MinLevel is { } minLevel)
        {
            sql.Append(" AND level >= $minLevel");
            parameters.Add(("$minLevel", (int)minLevel));
        }

        if (query.MaxRisk is { } maxRisk)
        {
            sql.Append(" AND risk <= $maxRisk");
            parameters.Add(("$maxRisk", (int)maxRisk));
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            sql.Append(" AND (name LIKE $text OR vendor LIKE $text OR install_path LIKE $text OR executable_path LIKE $text)");
            parameters.Add(("$text", $"%{query.Text.Trim()}%"));
        }

        sql.Append(" ORDER BY kind, name COLLATE NOCASE LIMIT $limit OFFSET $offset");
        parameters.Add(("$limit", query.Limit <= 0 ? 200 : query.Limit));
        parameters.Add(("$offset", Math.Max(0, query.Offset)));

        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql.ToString();
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        var result = new List<ToolRecord>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (JsonSerializer.Deserialize<ToolRecord>(reader.GetString(0), Json) is { } tool)
            {
                result.Add(tool);
            }
        }

        return result;
    }

    public async Task<DiscoverySummary?> GetLastRunAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT document FROM discovery_runs ORDER BY completed_at DESC LIMIT 1";
        if (await cmd.ExecuteScalarAsync() is not string document)
        {
            return null;
        }

        return JsonSerializer.Deserialize<DiscoverySummary>(document, Json);
    }

    public async Task<int> CountAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM tools";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private static async Task<ToolRecord?> LoadOneAsync(
        SqliteConnection connection, string toolId, SqliteTransaction? transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT document FROM tools WHERE tool_id = $id";
        cmd.Parameters.AddWithValue("$id", toolId);
        if (await cmd.ExecuteScalarAsync() is not string document)
        {
            return null;
        }

        return JsonSerializer.Deserialize<ToolRecord>(document, Json);
    }

    private static async Task<bool> ExistsAsync(
        SqliteConnection connection, string toolId, SqliteTransaction? transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT 1 FROM tools WHERE tool_id = $id";
        cmd.Parameters.AddWithValue("$id", toolId);
        return await cmd.ExecuteScalarAsync() is not null;
    }
}
