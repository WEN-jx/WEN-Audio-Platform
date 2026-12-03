using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// SetAssetFileState 的协议闭环验证（ADR-012）。
///
/// 这个方法此前只有服务层实现、没有协议入口，文档却让消费方去调用它
/// —— 属于"文档承诺了、代码调不到"。这里补上它之后就钉住三件事：
/// 1. 没有对应能力的客户端必须被拒（不能因为"注册过"就默认可写）；
/// 2. 标记 Missing 只改状态，**FileId 与 AssetId 都不能变**（身份不可丢失）；
/// 3. 改完能被 ListAssetFiles 读到（不是只写进库里、读不回来）。
/// </summary>
[Collection("Integration")]
public class AssetFileStateTests
{
    private readonly IntegrationHostFixture _fixture;

    public AssetFileStateTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId, params Capability[] capabilities) => new()
    {
        ApplicationId = $"{appId}-{Guid.CreateVersion7():N}",
        DisplayName = appId,
        Version = ProtocolVersions.Host,
        Kind = ApplicationKind.ThirdParty,
        Capabilities = capabilities,
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    /// <summary>造一个只存在于数据库里的资产（Platform 不碰磁盘，文件不必真实存在）。</summary>
    private static AssetDraft Draft(string fileName) => new()
    {
        Locations = [new AssetLocation { Path = Path.Combine(Path.GetTempPath(), fileName), IsPrimary = true }],
        Metadata = new AssetMetadata { FileName = fileName, Extension = ".wav" },
    };

    [Fact]
    public async Task SetAssetFileState_Without_Capability_Is_Denied()
    {
        await using var owner = new PlatformClient(
            Options("test.afstate.owner", Capability.AssetManagement, Capability.Organize));
        await using var reader = new PlatformClient(
            Options("test.afstate.reader", Capability.Search, Capability.Resolve));

        await owner.ConnectAsync();
        await reader.ConnectAsync();

        var fileName = $"afstate-deny-{Guid.CreateVersion7():N}.wav";
        var asset = await owner.CreateAssetAsync(Draft(fileName));
        var bound = await owner.BindAssetFileAsync(asset.AssetId, Path.Combine(Path.GetTempPath(), fileName));

        // Downloader/只读者不得改状态：状态是事实记录，不是随便能写的东西
        var denied = await Assert.ThrowsAsync<PlatformCallException>(
            () => reader.SetAssetFileStateAsync(bound.FileId, AssetFileState.Missing));

        Assert.Equal(ErrorCodes.CapabilityDenied, denied.Code);

        // 被拒之后状态不能已被改掉
        var after = await owner.ListAssetFilesAsync(asset.AssetId);
        var still = Assert.Single(after, f => f.FileId == bound.FileId);
        Assert.Equal(AssetFileState.Active, still.State);
    }

    [Fact]
    public async Task SetAssetFileState_Marks_Missing_Without_Changing_Identity()
    {
        await using var client = new PlatformClient(
            Options("test.afstate.ok", Capability.AssetManagement, Capability.Organize, Capability.Search));

        await client.ConnectAsync();

        var fileName = $"afstate-ok-{Guid.CreateVersion7():N}.wav";
        var path = Path.Combine(Path.GetTempPath(), fileName);
        var asset = await client.CreateAssetAsync(Draft(fileName));
        var bound = await client.BindAssetFileAsync(asset.AssetId, path);

        var updated = await client.SetAssetFileStateAsync(bound.FileId, AssetFileState.Missing);

        Assert.Equal(bound.FileId, updated.FileId);
        Assert.Equal(asset.AssetId, updated.AssetId);
        Assert.Equal(AssetFileState.Missing, updated.State);

        // 读得回来，而且是同一条位置记录
        var files = await client.ListAssetFilesAsync(asset.AssetId, includeHistory: true);
        var match = Assert.Single(files, f => f.FileId == bound.FileId);
        Assert.Equal(AssetFileState.Missing, match.State);

        // 资产本身仍然存在：文件没了不等于资产被删
        var reloaded = await client.GetAssetAsync(asset.AssetId);
        Assert.Equal(asset.AssetId, reloaded.AssetId);

        // 还能改回去
        var restored = await client.SetAssetFileStateAsync(bound.FileId, AssetFileState.Active);
        Assert.Equal(AssetFileState.Active, restored.State);
        Assert.Equal(bound.FileId, restored.FileId);
    }
}
