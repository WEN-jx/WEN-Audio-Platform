using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 生态只读查询的协议闭环。
///
/// 三条断言是有意挑的：
/// 1. 未启动的产品必须是 Offline 而不是消失——"没连上"和"不存在"是两件事；
/// 2. 尚未建库的 Designer 必须是 PendingIntegration，不能因为"登记表里有它"就显示成已接入；
/// 3. 未知 productId 必须报 PRODUCT_NOT_FOUND，而不是返回空对象。
/// </summary>
[Collection("Integration")]
public class EcosystemTests
{
    private readonly IntegrationHostFixture _fixture;

    public EcosystemTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions Options(string appId, ApplicationKind kind = ApplicationKind.ThirdParty) => new()
    {
        ApplicationId = $"{appId}-{Guid.CreateVersion7():N}",
        DisplayName = appId,
        Version = ProtocolVersions.Host,
        Kind = kind,
        Capabilities = [Capability.Search],
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    [Fact]
    public async Task EcosystemSnapshot_Lists_All_Products_And_Separates_Two_Flows()
    {
        await using var client = new PlatformClient(Options("test.eco.snapshot"));
        await client.ConnectAsync();

        var snapshot = await client.GetEcosystemSnapshotAsync();

        // 五个自有产品都在，且平台自身恒为 Online
        Assert.Contains(snapshot.Products, p => p.ProductId == EcosystemRegistry.CleanerId);
        Assert.Contains(snapshot.Products, p => p.ProductId == EcosystemRegistry.LibraryId);
        Assert.Contains(snapshot.Products, p => p.ProductId == EcosystemRegistry.AudioBusId);
        Assert.Contains(snapshot.Products,
            p => p.ProductId == EcosystemRegistry.PlatformId && p.RuntimeStatus == ProductRuntimeStatus.Online);

        // 没启动的产品是 Offline，不是从列表里消失
        var cleaner = Assert.Single(snapshot.Products, p => p.ProductId == EcosystemRegistry.CleanerId);
        Assert.Equal(ProductIntegrationState.Integrated, cleaner.IntegrationState);
        Assert.Equal(ProductRuntimeStatus.Offline, cleaner.RuntimeStatus);

        // Designer：产品级已接入（能连、能读），但创作工作流仍是规划。
        // 这两件事必须分开断言——混在一起就会把"没做"和"做了但没开"说成一样。
        var designer = Assert.Single(snapshot.Products, p => p.ProductId == EcosystemRegistry.DesignerId);
        Assert.Equal(ProductIntegrationState.Integrated, designer.IntegrationState);
        Assert.Equal(ProductRuntimeStatus.Offline, designer.RuntimeStatus);   // 本测试没注册它
        Assert.All(designer.Capabilities,
            c => Assert.Equal(ProductIntegrationState.PendingIntegration, c.IntegrationState));

        // 双流分开：数据流是产品→产品，能力流是平台→产品
        Assert.Contains(snapshot.Relations,
            r => r.Kind == EcosystemRelationKind.DataFlow
                 && r.From == EcosystemRegistry.CleanerId
                 && r.To == EcosystemRegistry.LibraryId
                 && !r.Mandatory);
        Assert.Contains(snapshot.Relations,
            r => r.Kind == EcosystemRelationKind.CapabilityFlow
                 && r.From == EcosystemRegistry.PlatformId
                 && r.To == EcosystemRegistry.DesignerId);

        // 边界必须显式写出来，而不是让调用方自己猜
        Assert.NotEmpty(snapshot.Caveats);
        Assert.Equal(ProtocolVersions.Current, snapshot.SchemaVersion);
    }

    [Fact]
    public async Task ListProducts_Reports_Online_For_The_Connected_Caller()
    {
        // 这里必须用**固定的** wen.sound-cleaner 身份注册：注册状态是按 ApplicationId 匹配的，
        // 加随机后缀会变成另一个应用，测不到"自己是否 Online"。
        await using var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = EcosystemRegistry.CleanerId,
            DisplayName = "WEN Sound Cleaner",
            Version = "1.0.1",
            Kind = ApplicationKind.SoundCleaner,
            Capabilities = [Capability.Scan],
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });
        await client.ConnectAsync();

        var products = await client.ListProductsAsync();

        // 它以 wen.sound-cleaner 身份注册，所以自己应该是 Online
        var cleaner = Assert.Single(products, p => p.ProductId == "wen.sound-cleaner");
        Assert.Equal(ProductRuntimeStatus.Online, cleaner.RuntimeStatus);
    }

    [Fact]
    public async Task GetProductManifest_Returns_Manifest_Or_ProductNotFound()
    {
        await using var client = new PlatformClient(Options("test.eco.manifest"));
        await client.ConnectAsync();

        var library = await client.GetProductManifestAsync(EcosystemRegistry.LibraryId);
        Assert.Equal("WEN Sound Library", library.Name);
        Assert.Equal(ApplicationKind.SoundLibrary, library.Kind);
        Assert.NotEmpty(library.Capabilities);
        Assert.NotEmpty(library.PermissionRequirements);
        Assert.NotEmpty(library.CallableInterfaces);

        var error = await Assert.ThrowsAsync<PlatformCallException>(
            () => client.GetProductManifestAsync("wen.does-not-exist"));
        Assert.Equal(ErrorCodes.ProductNotFound, error.Code);
    }

    [Fact]
    public async Task Ecosystem_Queries_Are_ReadOnly_And_Need_No_Capability()
    {
        // 只带 Search 的最小权限客户端也能读：这三个方法不改变状态，只暴露我们自己的产品登记。
        await using var client = new PlatformClient(Options("test.eco.readonly"));
        await client.ConnectAsync();

        var before = await client.ListProductsAsync();
        var snapshot = await client.GetEcosystemSnapshotAsync();
        var after = await client.ListProductsAsync();

        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Count, snapshot.Products.Count);
    }
}
