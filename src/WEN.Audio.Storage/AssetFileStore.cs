using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;

namespace WEN.Audio.Storage;

/// <summary>
/// 资产-文件映射存储（ADR-012）。表 asset_file_map 由 Platform 独占，应用数据库不动。
/// 关键不变量：
/// 1. 同一路径在同一时刻只有一行 Active（部分唯一索引 ux_afm_active_path 保证）；
/// 2. FileId 一旦分配，随文件走到底——移动/重命名只新增位置行，不改 FileId；
/// 3. 历史位置行永久保留（state=Superseded），"文件曾经在哪"可查。
/// </summary>
public sealed class AssetFileStore
{
    /// <summary>绑定路径到资产。幂等：同一 (资产, 路径) 重复调用返回同一 FileId / LocationId。</summary>
    public async Task<AssetFileRecord> BindAsync(
        WriteContext ctx, AssetId assetId, string path, string? contentHash = null, long? fileSize = null)
    {
        var normalized = NormalizePath(path);

        var active = await FindActiveByPathAsync(ctx.Connection, normalized, ctx.Transaction);
        if (active is not null)
        {
            if (!active.AssetId.Equals(assetId))
            {
                throw PlatformException.AssetFilePathConflict(normalized, active.AssetId, assetId);
            }

            if (NeedsRefresh(active, contentHash, fileSize))
            {
                var refreshed = active with
                {
                    ContentHash = contentHash ?? active.ContentHash,
                    FileSize = fileSize ?? active.FileSize,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                await WriteAsync(ctx, refreshed);
                return refreshed;
            }

            return active;
        }

        var record = new AssetFileRecord
        {
            FileId = FileId.New(),
            AssetId = assetId,
            LocationId = LocationId.New(),
            Path = normalized,
            State = AssetFileState.Active,
            ContentHash = contentHash,
            FileSize = fileSize,
        };

        await WriteAsync(ctx, record);
        return record;
    }

    /// <summary>
    /// 迁移或重命名：FileId 不变，旧位置转为历史行，新位置生成新 LocationId。
    /// 目标路径相同则原样返回（幂等，重复投递不会产生重复历史行）。
    /// </summary>
    public async Task<AssetFileRecord> MoveAsync(
        WriteContext ctx, FileId fileId, string newPath, string? contentHash = null, long? fileSize = null)
    {
        var normalized = NormalizePath(newPath);
        var current = await GetActiveAsync(ctx.Connection, fileId, ctx.Transaction)
            ?? throw PlatformException.AssetFileNotFound(fileId);

        if (string.Equals(current.Path, normalized, StringComparison.OrdinalIgnoreCase))
        {
            if (!NeedsRefresh(current, contentHash, fileSize))
            {
                return current;
            }

            var refreshedSame = current with
            {
                ContentHash = contentHash ?? current.ContentHash,
                FileSize = fileSize ?? current.FileSize,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await WriteAsync(ctx, refreshedSame);
            return refreshedSame;
        }

        var occupant = await FindActiveByPathAsync(ctx.Connection, normalized, ctx.Transaction);
        if (occupant is not null && !occupant.FileId.Equals(fileId))
        {
            throw PlatformException.AssetFilePathConflict(normalized, occupant.AssetId, current.AssetId);
        }

        var superseded = current with
        {
            State = AssetFileState.Superseded,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await WriteAsync(ctx, superseded);

        var moved = new AssetFileRecord
        {
            FileId = fileId,
            AssetId = current.AssetId,
            LocationId = LocationId.New(),
            Path = normalized,
            State = AssetFileState.Active,
            ContentHash = contentHash ?? current.ContentHash,
            FileSize = fileSize ?? current.FileSize,
        };
        await WriteAsync(ctx, moved);
        return moved;
    }

    /// <summary>标记当前文件状态（缺失/离线）。身份与历史保持不变。</summary>
    public async Task<AssetFileRecord> SetStateAsync(WriteContext ctx, FileId fileId, AssetFileState state)
    {
        var current = await GetActiveAsync(ctx.Connection, fileId, ctx.Transaction)
            ?? throw PlatformException.AssetFileNotFound(fileId);

        if (current.State == state)
        {
            return current;
        }

        var updated = current with { State = state, UpdatedAt = DateTimeOffset.UtcNow };
        await WriteAsync(ctx, updated);
        return updated;
    }

    public async Task<AssetFileRecord?> GetActiveAsync(
        SqliteConnection connection, FileId fileId, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"SELECT {Columns} FROM asset_file_map WHERE file_id = $f AND state IN (0, 1, 3) " +
                          "ORDER BY updated_at DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$f", fileId.Value);
        using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    public async Task<AssetFileRecord?> FindActiveByPathAsync(
        SqliteConnection connection, string path, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"SELECT {Columns} FROM asset_file_map WHERE path = $p COLLATE NOCASE AND state IN (0, 1, 3) " +
                          "ORDER BY updated_at DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$p", path);
        using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>某资产的全部文件（默认含历史位置）。</summary>
    public async Task<IReadOnlyList<AssetFileRecord>> ListByAssetAsync(
        SqliteConnection connection, AssetId assetId, bool includeHistory = true)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = includeHistory
            ? $"SELECT {Columns} FROM asset_file_map WHERE asset_id = $a ORDER BY created_at"
            : $"SELECT {Columns} FROM asset_file_map WHERE asset_id = $a AND state IN (0, 1, 3) ORDER BY created_at";
        cmd.Parameters.AddWithValue("$a", assetId.Value);

        var result = new List<AssetFileRecord>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(Read(reader));
        }

        return result;
    }

    public async Task<int> CountAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM asset_file_map";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private const string Columns =
        "location_id, file_id, asset_id, path, state, content_hash, file_size, created_at, updated_at";

    private static async Task WriteAsync(WriteContext ctx, AssetFileRecord record)
    {
        using var cmd = ctx.Connection.CreateCommand();
        cmd.Transaction = ctx.Transaction;
        cmd.CommandText = """
            INSERT INTO asset_file_map
                (location_id, file_id, asset_id, path, state, content_hash, file_size, created_at, updated_at)
            VALUES ($loc, $file, $asset, $path, $state, $hash, $size, $created, $updated)
            ON CONFLICT(location_id) DO UPDATE SET
                path = excluded.path,
                state = excluded.state,
                content_hash = excluded.content_hash,
                file_size = excluded.file_size,
                updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$loc", record.LocationId.Value);
        cmd.Parameters.AddWithValue("$file", record.FileId.Value);
        cmd.Parameters.AddWithValue("$asset", record.AssetId.Value);
        cmd.Parameters.AddWithValue("$path", record.Path);
        cmd.Parameters.AddWithValue("$state", (int)record.State);
        cmd.Parameters.AddWithValue("$hash", (object?)record.ContentHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", (object?)record.FileSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", PlatformClock.Format(record.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", PlatformClock.Format(record.UpdatedAt));
        await cmd.ExecuteNonQueryAsync();
    }

    private static AssetFileRecord Read(SqliteDataReader reader) => new()
    {
        LocationId = LocationId.Parse(reader.GetString(0)),
        FileId = FileId.Parse(reader.GetString(1)),
        AssetId = AssetId.Parse(reader.GetString(2)),
        Path = reader.GetString(3),
        State = (AssetFileState)reader.GetInt32(4),
        ContentHash = reader.IsDBNull(5) ? null : reader.GetString(5),
        FileSize = reader.IsDBNull(6) ? null : reader.GetInt64(6),
        CreatedAt = DateTimeOffset.Parse(reader.GetString(7)),
        UpdatedAt = DateTimeOffset.Parse(reader.GetString(8)),
    };

    private static bool NeedsRefresh(AssetFileRecord existing, string? contentHash, long? fileSize) =>
        (contentHash is not null && !string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal))
        || (fileSize is not null && existing.FileSize != fileSize);

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw PlatformException.Param("path is required.");
        }

        var trimmed = path.Trim();
        if (!Path.IsPathRooted(trimmed))
        {
            throw PlatformException.Param($"path must be absolute: '{trimmed}'.");
        }

        return trimmed;
    }
}
