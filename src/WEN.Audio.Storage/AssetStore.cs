using System.Text.Json;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>资产投影存储：document 存全量 Asset JSON；索引进独立列。</summary>
public sealed class AssetStore
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Wire;

    public async Task UpsertAsync(WriteContext ctx, Asset asset)
    {
        var doc = JsonSerializer.Serialize(asset, Json);

        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO assets (asset_id, state, content_hash, hash_status, primary_path,
                                file_name, created_at, updated_at, document)
            VALUES ($asset_id, $state, $hash, $hash_status, $primary_path, $file_name,
                    $created_at, $updated_at, $document)
            ON CONFLICT(asset_id) DO UPDATE SET
                state = excluded.state,
                content_hash = excluded.content_hash,
                hash_status = excluded.hash_status,
                primary_path = excluded.primary_path,
                file_name = excluded.file_name,
                updated_at = excluded.updated_at,
                document = excluded.document
            """;
        cmd.Parameters.AddWithValue("$asset_id", asset.AssetId.Value);
        cmd.Parameters.AddWithValue("$state", asset.State.ToString());
        cmd.Parameters.AddWithValue("$hash", (object?)asset.Content.Hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hash_status", (int)asset.Content.Status);
        cmd.Parameters.AddWithValue("$primary_path", (object?)asset.PrimaryPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$file_name", (object?)asset.Metadata.FileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", PlatformClock.Format(asset.CreatedAt));
        cmd.Parameters.AddWithValue("$updated_at", PlatformClock.Format(asset.UpdatedAt));
        cmd.Parameters.AddWithValue("$document", doc);
        await cmd.ExecuteNonQueryAsync();

        await SyncLocationsAsync(ctx, asset);
        await SyncRelationshipsAsync(ctx, asset);
    }

    private static async Task SyncLocationsAsync(WriteContext ctx, Asset asset)
    {
        using var del = ctx.Connection.CreateCommand();
        del.Transaction = ctx.Transaction;
        del.CommandText = "DELETE FROM asset_locations WHERE asset_id = $a";
        del.Parameters.AddWithValue("$a", asset.AssetId.Value);
        await del.ExecuteNonQueryAsync();

        foreach (var loc in asset.Locations)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT OR REPLACE INTO asset_locations (asset_id, path, state, volume_id, is_primary)
                VALUES ($a, $p, $s, $v, $primary)
                """;
            cmd.Parameters.AddWithValue("$a", asset.AssetId.Value);
            cmd.Parameters.AddWithValue("$p", loc.Path);
            cmd.Parameters.AddWithValue("$s", (int)loc.State);
            cmd.Parameters.AddWithValue("$v", (object?)loc.VolumeId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$primary", loc.IsPrimary ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task SyncRelationshipsAsync(WriteContext ctx, Asset asset)
    {
        using var del = ctx.Connection.CreateCommand();
        del.Transaction = ctx.Transaction;
        del.CommandText = "DELETE FROM asset_relationships WHERE from_asset_id = $a";
        del.Parameters.AddWithValue("$a", asset.AssetId.Value);
        await del.ExecuteNonQueryAsync();

        foreach (var rel in asset.Relationships)
        {
            using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = """
                INSERT OR REPLACE INTO asset_relationships
                    (relationship_id, from_asset_id, to_asset_id, kind, task_id, created_at)
                VALUES ($id, $from, $to, $kind, $task, $t)
                """;
            cmd.Parameters.AddWithValue("$id", rel.RelationshipId);
            cmd.Parameters.AddWithValue("$from", rel.FromAssetId.Value);
            cmd.Parameters.AddWithValue("$to", rel.ToAssetId.Value);
            cmd.Parameters.AddWithValue("$kind", (int)rel.Kind);
            cmd.Parameters.AddWithValue("$task", (object?)rel.TaskId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$t", PlatformClock.Format(rel.CreatedAt));
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task<Asset?> GetAsync(SqliteConnection connection, AssetId assetId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT document FROM assets WHERE asset_id = $a";
        cmd.Parameters.AddWithValue("$a", assetId.Value);
        var doc = await cmd.ExecuteScalarAsync() as string;
        return doc is null ? null : JsonSerializer.Deserialize<Asset>(doc, Json);
    }

    public async Task<Asset?> GetByPathAsync(SqliteConnection connection, string path)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT a.document FROM assets a
            JOIN asset_locations l ON l.asset_id = a.asset_id
            WHERE l.path = $p COLLATE NOCASE
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$p", path);
        var doc = await cmd.ExecuteScalarAsync() as string;
        return doc is null ? null : JsonSerializer.Deserialize<Asset>(doc, Json);
    }

    public async Task<PagedResult<Asset>> SearchAsync(SqliteConnection connection, AssetSearchQuery q)
    {
        var where = new List<string>();
        void Add(string clause)
        {
            where.Add(clause);
        }

        var cmd = connection.CreateCommand();
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            Add("(a.file_name LIKE $text OR a.document LIKE $text2)");
            cmd.Parameters.AddWithValue("$text", $"%{q.Text}%");
            cmd.Parameters.AddWithValue("$text2", $"%{q.Text}%");
        }

        if (!string.IsNullOrWhiteSpace(q.FileName))
        {
            Add("a.file_name LIKE $file");
            cmd.Parameters.AddWithValue("$file", $"%{q.FileName}%");
        }

        if (!string.IsNullOrWhiteSpace(q.ContentId))
        {
            Add("a.content_hash = $hash");
            cmd.Parameters.AddWithValue("$hash", q.ContentId);
        }

        if (q.AssetId is not null)
        {
            Add("a.asset_id = $asset");
            cmd.Parameters.AddWithValue("$asset", q.AssetId.Value.Value);
        }

        if (q.States is { Count: > 0 })
        {
            var names = q.States.Select(s => s.ToString()).ToArray();
            Add($"a.state IN ({string.Join(",", names.Select((_, i) => $"$st{i}"))})");
            for (var i = 0; i < names.Length; i++)
            {
                cmd.Parameters.AddWithValue($"$st{i}", names[i]);
            }
        }

        if (!string.IsNullOrWhiteSpace(q.Tag))
        {
            Add(@"a.document LIKE $tag ESCAPE '\'");
            cmd.Parameters.AddWithValue("$tag", $"%\"name\":\"{EscapeLike(q.Tag)}\"%");
        }

        // v1.2：这两个过滤器此前在文档里声明、在代码里被静默忽略（会返回错误结果集）。
        // 现在按 document 原文匹配实现——可用但非索引加速，扫描范围受 assets 行数限制。
        if (q.LibraryIds is { Count: > 0 })
        {
            var parts = new List<string>();
            for (var i = 0; i < q.LibraryIds.Count; i++)
            {
                parts.Add($"a.document LIKE $lib{i} ESCAPE '\\'");
                cmd.Parameters.AddWithValue($"$lib{i}", $"%\"libraryId\":\"{EscapeLike(q.LibraryIds[i])}\"%");
            }

            Add("(" + string.Join(" OR ", parts) + ")");
        }

        if (!string.IsNullOrWhiteSpace(q.CategoryId))
        {
            Add(@"a.document LIKE $cat ESCAPE '\'");
            cmd.Parameters.AddWithValue("$cat", $"%\"categoryId\":\"{EscapeLike(q.CategoryId)}\"%");
        }

        var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, 500);
        var offset = (page - 1) * pageSize;

        cmd.CommandText = $"""
            SELECT a.document FROM assets a {whereSql}
            ORDER BY a.created_at DESC
            LIMIT $limit OFFSET $offset
            """;
        cmd.Parameters.AddWithValue("$limit", pageSize);
        cmd.Parameters.AddWithValue("$offset", offset);

        var items = new List<Asset>();
        using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var asset = JsonSerializer.Deserialize<Asset>(reader.GetString(0), Json);
                if (asset is not null)
                {
                    items.Add(asset);
                }
            }
        }

        var total = await CountAsync(connection, whereSql, cmd);

        return new PagedResult<Asset>
        {
            Items = items,
            TotalCount = total,
            Page = page,
            PageSize = pageSize,
        };
    }

    /// <summary>转义 LIKE 元字符，避免用户输入里的 % / _ 变成通配符。</summary>
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static async Task<int> CountAsync(SqliteConnection connection, string whereSql, SqliteCommand source)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM assets a {whereSql}";
        foreach (SqliteParameter p in source.Parameters)
        {
            if (p.ParameterName is "$limit" or "$offset")
            {
                continue;
            }

            cmd.Parameters.Add(new SqliteParameter(p.ParameterName, p.Value));
        }

        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task<IReadOnlyList<Asset>> GetManyAsync(SqliteConnection connection, IEnumerable<AssetId> assetIds)
    {
        var ids = assetIds.Select(i => i.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var names = string.Join(",", ids.Select((_, i) => $"$a{i}"));
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT document FROM assets WHERE asset_id IN ({names})";
        for (var i = 0; i < ids.Length; i++)
        {
            cmd.Parameters.AddWithValue($"$a{i}", ids[i]);
        }

        var result = new List<Asset>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var asset = JsonSerializer.Deserialize<Asset>(reader.GetString(0), Json);
            if (asset is not null)
            {
                result.Add(asset);
            }
        }

        return result;
    }

    public async Task<int> CountAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM assets";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }
}
