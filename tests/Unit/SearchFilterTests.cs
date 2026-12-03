using WEN.Audio.Contracts;
using WEN.Audio.Storage;

namespace Unit;

/// <summary>
/// 检索过滤器必须真的生效。此前 libraryIds / categoryId 在契约里声明、
/// 在存储层被静默忽略（返回错误结果集），属于"文档说有、代码没做"的典型。
/// </summary>
public class SearchFilterTests : IAsyncLifetime, IDisposable
{
    private readonly string _root;
    private readonly PlatformDatabase _db;
    private readonly AssetStore _store = new();

    public SearchFilterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-search-{Guid.CreateVersion7():N}");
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

    private async Task<AssetId> AddAsync(string name, string? libraryId, string? categoryId, params string[] tags)
    {
        var asset = new Asset
        {
            AssetId = AssetId.New(),
            Locations = [new AssetLocation { Path = $@"E:\s\{name}", IsPrimary = true }],
            Libraries = libraryId is null ? [] : [new LibraryRef { LibraryId = libraryId }],
            Metadata = new AssetMetadata { FileName = name },
            // 标签与分类属于用户元数据（Library 所有权），不是扫描元数据
            User = new UserMetadata
            {
                Category = categoryId is null
                    ? null
                    : new Category { CategoryId = categoryId, Source = MetadataSource.User },
                Tags = [.. tags.Select(t => new Tag { Name = t, Source = MetadataSource.User })],
            },
        };
        await _db.WriteAsync(ctx => _store.UpsertAsync(ctx, asset));
        return asset.AssetId;
    }

    [Fact]
    public async Task LibraryIds_Filter_Is_Applied()
    {
        var inLib = await AddAsync("a.wav", "lib-1", null);
        await AddAsync("b.wav", "lib-2", null);

        var result = await _db.ReadAsync(conn => _store.SearchAsync(conn, new AssetSearchQuery
        {
            LibraryIds = ["lib-1"],
        }));

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(inLib, Assert.Single(result.Items).AssetId);
    }

    [Fact]
    public async Task CategoryId_Filter_Is_Applied()
    {
        var rain = await AddAsync("rain.wav", null, "WEATHER-Rain");
        await AddAsync("wind.wav", null, "WIND");

        var result = await _db.ReadAsync(conn => _store.SearchAsync(conn, new AssetSearchQuery
        {
            CategoryId = "WEATHER-Rain",
        }));

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(rain, Assert.Single(result.Items).AssetId);
    }

    [Fact]
    public async Task Tag_Filter_Matches_Exact_Tag_Name()
    {
        var hit = await AddAsync("door.wav", null, null, "door", "close");
        await AddAsync("window.wav", null, null, "window");

        var result = await _db.ReadAsync(conn => _store.SearchAsync(conn, new AssetSearchQuery
        {
            Tag = "door",
        }));

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(hit, Assert.Single(result.Items).AssetId);
    }

    [Fact]
    public async Task Like_Metacharacters_In_Filter_Do_Not_Become_Wildcards()
    {
        await AddAsync("a.wav", null, "CAT-A");
        await AddAsync("b.wav", null, "CAT_B");

        // 若 % 未转义，"CAT%" 会匹配到所有分类；转义后应命中 0 条
        var result = await _db.ReadAsync(conn => _store.SearchAsync(conn, new AssetSearchQuery
        {
            CategoryId = "CAT%",
        }));

        Assert.Equal(0, result.TotalCount);
    }
}
