using System.Text.Json;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>
/// 增量扫描状态（ADR-016）。
///
/// 每个"扫描器@根目录"是一个作用域，记一份目录签名。
/// 签名没变就跳过——这是让扫描变轻的唯一手段：不去看内容，只看"容器有没有动过"。
/// </summary>
public sealed class ScanStateStore
{
    public async Task<string?> GetSignatureAsync(SqliteConnection connection, string scope)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT signature FROM scan_state WHERE scope = $s";
        cmd.Parameters.AddWithValue("$s", scope);
        return await cmd.ExecuteScalarAsync() as string;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetAllSignaturesAsync(SqliteConnection connection)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT scope, signature FROM scan_state";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }

    public async Task SetSignatureAsync(WriteContext ctx, string scope, string signature, int recordCount)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO scan_state (scope, signature, last_scanned_at, record_count)
            VALUES ($s, $sig, $at, $n)
            ON CONFLICT(scope) DO UPDATE SET
                signature = excluded.signature,
                last_scanned_at = excluded.last_scanned_at,
                record_count = excluded.record_count
            """;
        cmd.Parameters.AddWithValue("$s", scope);
        cmd.Parameters.AddWithValue("$sig", signature);
        cmd.Parameters.AddWithValue("$at", PlatformClock.NowText());
        cmd.Parameters.AddWithValue("$n", recordCount);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>丢弃某些作用域的状态（用户强制全量时用）。</summary>
    public async Task ClearAsync(WriteContext ctx, IEnumerable<string> scopes)
    {
        foreach (var scope in scopes)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "DELETE FROM scan_state WHERE scope = $s";
            cmd.Parameters.AddWithValue("$s", scope);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>音源库根目录（用户配置 + 自动探测结果）。</summary>
public sealed class LibraryRootStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    public async Task<IReadOnlyList<LibraryRoot>> ListAsync(SqliteConnection connection)
    {
        var result = new List<LibraryRoot>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT path, label, source, added_at, is_available, discovered_count FROM library_roots ORDER BY path";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new LibraryRoot
            {
                Path = reader.GetString(0),
                Label = reader.IsDBNull(1) ? null : reader.GetString(1),
                Source = reader.GetString(2),
                AddedAt = DateTimeOffset.TryParse(reader.GetString(3), out var at) ? at : DateTimeOffset.UtcNow,
                IsAvailable = reader.GetInt32(4) != 0,
                DiscoveredCount = reader.GetInt32(5),
            });
        }

        return result;
    }

    public async Task UpsertAsync(WriteContext ctx, LibraryRoot root)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO library_roots (path, label, source, added_at, is_available, discovered_count)
            VALUES ($p, $l, $src, $at, $avail, $count)
            ON CONFLICT(path) DO UPDATE SET
                label = COALESCE(excluded.label, library_roots.label),
                is_available = excluded.is_available,
                discovered_count = excluded.discovered_count
            """;
        cmd.Parameters.AddWithValue("$p", root.Path);
        cmd.Parameters.AddWithValue("$l", (object?)root.Label ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$src", root.Source);
        cmd.Parameters.AddWithValue("$at", PlatformClock.Format(root.AddedAt));
        cmd.Parameters.AddWithValue("$avail", root.IsAvailable ? 1 : 0);
        cmd.Parameters.AddWithValue("$count", root.DiscoveredCount);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<bool> RemoveAsync(WriteContext ctx, string path)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = "DELETE FROM library_roots WHERE path = $p";
        cmd.Parameters.AddWithValue("$p", path);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> ExistsAsync(SqliteConnection connection, string path)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM library_roots WHERE path = $p";
        cmd.Parameters.AddWithValue("$p", path);
        return await cmd.ExecuteScalarAsync() is not null;
    }
}

/// <summary>扫描变化记录（只增，不覆盖）——"上一次扫描到底动了什么"靠它回答。</summary>
public sealed class ScanChangeStore
{
    public async Task AppendAsync(WriteContext ctx, IEnumerable<ScanChange> changes)
    {
        foreach (var change in changes)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT INTO discovery_changes (run_id, tool_id, tool_name, kind, changed_at, detail)
                VALUES ($run, $id, $name, $kind, $at, $detail)
                """;
            cmd.Parameters.AddWithValue("$run", change.RunId);
            cmd.Parameters.AddWithValue("$id", change.ToolId);
            cmd.Parameters.AddWithValue("$name", change.ToolName);
            cmd.Parameters.AddWithValue("$kind", (int)change.Kind);
            cmd.Parameters.AddWithValue("$at", PlatformClock.Format(change.At));
            cmd.Parameters.AddWithValue("$detail", (object?)change.Detail ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task<IReadOnlyList<ScanChange>> ForRunAsync(SqliteConnection connection, string runId)
    {
        var result = new List<ScanChange>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT run_id, tool_id, tool_name, kind, changed_at, detail
            FROM discovery_changes WHERE run_id = $run ORDER BY change_id
            """;
        cmd.Parameters.AddWithValue("$run", runId);
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new ScanChange
            {
                RunId = reader.GetString(0),
                ToolId = reader.GetString(1),
                ToolName = reader.GetString(2),
                Kind = (ScanChangeKind)reader.GetInt32(3),
                At = DateTimeOffset.TryParse(reader.GetString(4), out var at) ? at : DateTimeOffset.UtcNow,
                Detail = reader.IsDBNull(5) ? null : reader.GetString(5),
            });
        }

        return result;
    }

    /// <summary>最近若干次扫描的概要（不含逐条变化，按需再查）。</summary>
    public async Task<IReadOnlyList<ScanRunInfo>> RecentRunsAsync(SqliteConnection connection, int limit)
    {
        var result = new List<ScanRunInfo>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT run_id, started_at, completed_at, total_found, added, updated,
                   unchanged, missing, elapsed_ms, document
            FROM discovery_runs ORDER BY completed_at DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 100));
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var document = reader.IsDBNull(9) ? null : reader.GetString(9);
            var summary = document is null
                ? null
                : JsonSerializer.Deserialize<DiscoverySummary>(document, JsonDefaults.Wire);

            result.Add(new ScanRunInfo
            {
                RunId = reader.GetString(0),
                StartedAt = DateTimeOffset.TryParse(reader.GetString(1), out var s) ? s : DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.TryParse(reader.GetString(2), out var e) ? e : DateTimeOffset.UtcNow,
                TotalFound = reader.GetInt32(3),
                Added = reader.GetInt32(4),
                Updated = reader.GetInt32(5),
                Unchanged = reader.GetInt32(6),
                Missing = reader.GetInt32(7),
                Moved = summary?.Moved ?? 0,
                Incremental = summary?.Incremental ?? false,
                SkippedScopes = summary?.SkippedScopes ?? [],
                ElapsedMilliseconds = reader.GetInt64(8),
            });
        }

        return result;
    }
}

/// <summary>插件探测上报（原始证据，保留每一次）。</summary>
public sealed class PluginProbeStore
{
    public async Task<int> AppendAsync(WriteContext ctx, PluginProbeReport report, string? toolId)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO plugin_probe_reports
                (tool_id, cid, reported_by, load_outcome, parameters_read, parameters_write,
                 audio_processed, automation, notes, reported_at)
            VALUES ($tool, $cid, $by, $load, $pr, $pw, $audio, $auto, $notes, $at)
            """;
        cmd.Parameters.AddWithValue("$tool", (object?)toolId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cid", (object?)report.Cid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$by", report.ReportedBy);
        cmd.Parameters.AddWithValue("$load", (int)report.Load);
        cmd.Parameters.AddWithValue("$pr", report.ParametersReadable is null ? DBNull.Value : report.ParametersReadable.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$pw", report.ParametersWritable is null ? DBNull.Value : report.ParametersWritable.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$audio", report.AudioProcessed is null ? DBNull.Value : report.AudioProcessed.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$auto", report.AutomationVerified is null ? DBNull.Value : report.AutomationVerified.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$notes", (object?)report.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", PlatformClock.Format(report.ReportedAt));
        return await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>某个工具最近一次上报（按 cid 或 toolId 匹配）。</summary>
    public async Task<PluginProbeReport?> LatestAsync(SqliteConnection connection, string? toolId, string? cid)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT reported_by, load_outcome, parameters_read, parameters_write,
                   audio_processed, automation, notes, reported_at, cid
            FROM plugin_probe_reports
            WHERE ($tool IS NOT NULL AND tool_id = $tool)
               OR ($cid IS NOT NULL AND cid = $cid COLLATE NOCASE)
            ORDER BY report_id DESC LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$tool", (object?)toolId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cid", (object?)cid ?? DBNull.Value);

        using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new PluginProbeReport
        {
            ReportedBy = reader.GetString(0),
            Load = (PluginLoadOutcome)reader.GetInt32(1),
            ParametersReadable = reader.IsDBNull(2) ? null : reader.GetInt32(2) != 0,
            ParametersWritable = reader.IsDBNull(3) ? null : reader.GetInt32(3) != 0,
            AudioProcessed = reader.IsDBNull(4) ? null : reader.GetInt32(4) != 0,
            AutomationVerified = reader.IsDBNull(5) ? null : reader.GetInt32(5) != 0,
            Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
            ReportedAt = DateTimeOffset.TryParse(reader.GetString(7), out var at) ? at : DateTimeOffset.UtcNow,
            Cid = reader.IsDBNull(8) ? null : reader.GetString(8),
            ToolId = toolId,
            Name = null,
        };
    }
}
