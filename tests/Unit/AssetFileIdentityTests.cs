using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Unit;

/// <summary>
/// 公共文件身份（ADR-012）：FileId 稳定、LocationId 随位置变化、历史位置可追溯。
/// 这些是"重命名/移动后资产身份不丢"的底层保证。
/// </summary>
public class AssetFileIdentityTests : IAsyncLifetime, IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;
    private readonly AssetFileStore _files = new();
    private readonly AssetStore _assets = new();

    public AssetFileIdentityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-filemap-{Guid.CreateVersion7():N}");
        _db = new PlatformDatabase(StorageOptions.ForDirectory(_root));
    }

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    public void Dispose()
    {
        _db.DisposeAsync().AsTask().Wait();
        try
        {
            // 连接池仍持有 .db 句柄，不清池 Directory.Delete 必失败；
            // 这个异常以前被 catch 吞掉，所以临时目录一直在 %TEMP% 里堆积。
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<AssetId> NewAssetAsync(string path)
    {
        var asset = new Asset
        {
            AssetId = AssetId.New(),
            Locations = [new AssetLocation { Path = path, IsPrimary = true }],
            Metadata = new AssetMetadata { FileName = Path.GetFileName(path) },
        };
        await _db.WriteAsync(ctx => _assets.UpsertAsync(ctx, asset));
        return asset.AssetId;
    }

    [Fact]
    public void FileId_And_LocationId_Are_Distinct_And_Parseable()
    {
        var file = FileId.New();
        var loc = LocationId.New();

        Assert.NotEqual(file.Value, loc.Value);
        Assert.Equal(file, FileId.Parse($"file:{file.Value}"));
        Assert.Equal(loc, LocationId.Parse($"loc:{loc.Value}"));
        Assert.False(FileId.TryParse("not-a-guid", out _));
        Assert.False(FileId.TryParse(Guid.Empty.ToString(), out _));
        Assert.False(LocationId.TryParse("", out _));
        Assert.StartsWith("file:", file.ToPrefixedString());
    }

    [Fact]
    public async Task Bind_Is_Idempotent_And_Keeps_Identity()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");

        var first = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"E:\lib\a.wav"));
        var second = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"e:\lib\A.WAV"));

        Assert.Equal(first.FileId, second.FileId);
        Assert.Equal(first.LocationId, second.LocationId);
        Assert.Equal(assetId, second.AssetId);
    }

    [Fact]
    public async Task One_Asset_Can_Have_Multiple_Files()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");

        // 同一内容的两个物理副本：两个 FileId，同一个 AssetId
        var copy1 = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"E:\lib\a.wav"));
        var copy2 = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"F:\backup\a.wav"));

        Assert.NotEqual(copy1.FileId, copy2.FileId);

        var all = await _db.ReadAsync(conn => _files.ListByAssetAsync(conn, assetId, includeHistory: false));
        Assert.Equal(2, all.Count);
        Assert.All(all, r => Assert.Equal(assetId, r.AssetId));
    }

    [Fact]
    public async Task Move_Keeps_FileId_And_Records_History()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");
        var bound = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"E:\lib\a.wav"));

        var moved = await _db.WriteAsync(ctx => _files.MoveAsync(ctx, bound.FileId, @"F:\other\a.wav"));

        Assert.Equal(bound.FileId, moved.FileId);                 // 身份不变
        Assert.NotEqual(bound.LocationId, moved.LocationId);      // 位置是新事实
        Assert.Equal(@"F:\other\a.wav", moved.Path);
        Assert.Equal(AssetFileState.Active, moved.State);

        var history = await _db.ReadAsync(conn => _files.ListByAssetAsync(conn, assetId, includeHistory: true));
        Assert.Equal(2, history.Count);
        var old = Assert.Single(history, r => r.LocationId.Equals(bound.LocationId));
        Assert.Equal(AssetFileState.Superseded, old.State);
        Assert.Equal(@"E:\lib\a.wav", old.Path);

        var current = await _db.ReadAsync(conn => _files.ListByAssetAsync(conn, assetId, includeHistory: false));
        Assert.Single(current);
    }

    [Fact]
    public async Task Rename_Same_Path_Is_NoOp()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");
        var bound = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"E:\lib\a.wav"));

        var again = await _db.WriteAsync(ctx => _files.MoveAsync(ctx, bound.FileId, @"E:\lib\A.WAV"));

        Assert.Equal(bound.LocationId, again.LocationId);
        var history = await _db.ReadAsync(conn => _files.ListByAssetAsync(conn, assetId, includeHistory: true));
        Assert.Single(history); // 重复投递不得制造多余历史行
    }

    [Fact]
    public async Task Move_Onto_Occupied_Path_Is_Rejected()
    {
        var assetA = await NewAssetAsync(@"E:\lib\a.wav");
        var assetB = await NewAssetAsync(@"E:\lib\b.wav");
        var fileA = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetA, @"E:\lib\a.wav"));
        await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetB, @"E:\lib\b.wav"));

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _db.WriteAsync(ctx => _files.MoveAsync(ctx, fileA.FileId, @"E:\lib\b.wav")));

        Assert.Equal(ErrorCodes.AssetFilePathConflict, ex.Code);
    }

    [Fact]
    public async Task Bind_Path_Owned_By_Another_Asset_Is_Rejected()
    {
        var assetA = await NewAssetAsync(@"E:\lib\a.wav");
        var assetB = await NewAssetAsync(@"E:\lib\b.wav");
        await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetA, @"E:\lib\a.wav"));

        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _db.WriteAsync(ctx => _files.BindAsync(ctx, assetB, @"E:\lib\a.wav")));

        Assert.Equal(ErrorCodes.AssetFilePathConflict, ex.Code);
    }

    [Fact]
    public async Task Relative_Path_Is_Rejected()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");
        var ex = await Assert.ThrowsAsync<PlatformException>(() =>
            _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"lib\a.wav")));
        Assert.Equal(ErrorCodes.InvalidParams, ex.Code);
    }

    [Fact]
    public async Task Missing_State_Keeps_Identity_Findable()
    {
        var assetId = await NewAssetAsync(@"E:\lib\a.wav");
        var bound = await _db.WriteAsync(ctx => _files.BindAsync(ctx, assetId, @"E:\lib\a.wav"));

        var missing = await _db.WriteAsync(ctx =>
            _files.SetStateAsync(ctx, bound.FileId, AssetFileState.Missing));

        Assert.Equal(bound.FileId, missing.FileId);
        Assert.Equal(bound.LocationId, missing.LocationId);
        Assert.Equal(AssetFileState.Missing, missing.State);

        // 文件暂时不可访问，身份仍然可查——不得据此删除资产
        var byPath = await _db.ReadAsync(conn => _files.FindActiveByPathAsync(conn, @"E:\lib\a.wav"));
        Assert.NotNull(byPath);
        Assert.Equal(bound.FileId, byPath!.FileId);
    }
}
