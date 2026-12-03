using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 本机能力说明书端到端（ADR-015 / 验收测试 1–9 的协议层部分）。
///
/// 全部走真实流程：真 Host 进程内、真命名管道、真 SQLite、真 SDK。
/// 扫描根指向临时夹具目录（RootsOnly），因此结论与本机装了什么无关、可重复。
/// </summary>
[Collection("Integration")]
public class ToolCatalogTests : IDisposable
{
    private readonly IntegrationHostFixture _fixture;
    private readonly string _root;

    public ToolCatalogTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
        _root = Path.Combine(Path.GetTempPath(), $"wen-cat-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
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

    /// <summary>一个声明了能力说明书权限的客户端（模拟 Library / Sound Designer）。</summary>
    private async Task<PlatformClient> CreateClientAsync(
        string applicationId, ApplicationKind kind, params string[] declarations)
    {
        var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = $"{applicationId}-{Guid.CreateVersion7():N}",
            DisplayName = applicationId,
            Version = ProtocolVersions.Host,
            Kind = kind,
            Capabilities = [Capability.Search],
            CapabilityDeclarations = declarations
                .Select(d => new CapabilityDeclaration { Name = d })
                .ToList(),
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });

        await client.ConnectAsync();
        return client;
    }

    private static string SampleBinary => typeof(ToolCatalogTests).Assembly.Location;

    /// <summary>
    /// 造一个真实结构的 .vst3 bundle。插件名在夹具内唯一，
    /// 这样测试之间即使共用同一个 Host 数据库，按名字查询也不会互相命中。
    /// </summary>
    private string CreateBundle(string folder, string bundleFileName, string name, string vendor, string version)
    {
        var bundle = Path.Combine(_root, folder, bundleFileName);
        var contents = Path.Combine(bundle, "Contents");
        var arch = Path.Combine(contents, "x86_64-win");
        Directory.CreateDirectory(arch);

        var moduleInfo = new JsonObject
        {
            ["Name"] = name,
            ["Vendor"] = vendor,
            ["Version"] = version,
            ["Classes"] = new JsonArray
            {
                new JsonObject { ["CID"] = Guid.NewGuid().ToString(), ["Name"] = name },
            },
        };

        File.WriteAllText(Path.Combine(contents, "moduleinfo.json"), moduleInfo.ToJsonString());
        File.Copy(SampleBinary, Path.Combine(arch, bundleFileName), overwrite: true);
        return bundle;
    }

    private static DiscoveryRequest ScopedScan(string root) => new()
    {
        Kinds = [ToolKind.Vst3Plugin],
        RootsOnly = true,
        ExtraRoots = [root],
    };

    [Fact]
    public async Task Test01_Full_Flow_Discover_List_Get_Catalog()
    {
        CreateBundle("flow", "Flow Plugin.vst3", "Flow Plugin", "WEN Test", "1.3.0");
        await using var client = await CreateClientAsync(
            "wen.sound-library",
            ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead,
            CapabilityNames.CapabilityDiscover);

        var summary = await client.DiscoverToolsAsync(ScopedScan(_root));
        Assert.True(summary.TotalFound >= 1, "fixture plugin should be discovered");
        Assert.True(summary.Added >= 1);
        Assert.NotNull(summary.RunId);

        var tools = await client.ListToolsAsync(new ToolQuery { Kinds = [ToolKind.Vst3Plugin], Text = "Flow Plugin" });
        var tool = Assert.Single(tools);
        Assert.Equal(ToolKind.Vst3Plugin, tool.Kind);
        Assert.Equal("1.3.0", tool.Version);
        Assert.NotEmpty(tool.ToolId);

        var single = await client.GetToolAsync(tool.ToolId);
        Assert.Equal(tool.ToolId, single.ToolId);
        Assert.NotEmpty(single.Capabilities);

        var catalog = await client.GetToolCatalogAsync();
        Assert.Equal("1.0", catalog.SchemaVersion);
        Assert.Equal(ProtocolVersions.Current, catalog.ProtocolVersion);
        Assert.Contains(catalog.Tools, t => t.ToolId == tool.ToolId);
        Assert.NotEmpty(catalog.Caveats);
    }

    [Fact]
    public async Task Test06_Rescan_Detects_Changed_Version()
    {
        var bundle = CreateBundle("rescan", "Rescan Plugin.vst3", "Rescan Plugin", "WEN Test", "1.0.0");
        await using var client = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);

        var first = await client.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "rescan")));
        Assert.True(first.Added >= 1);

        // 升级插件：改写模块清单版本号，目录不变
        var moduleInfoPath = Path.Combine(bundle, "Contents", "moduleinfo.json");
        var json = JsonNode.Parse(File.ReadAllText(moduleInfoPath))!.AsObject();
        json["Version"] = "2.0.0";
        File.WriteAllText(moduleInfoPath, json.ToJsonString());

        var second = await client.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "rescan")));
        Assert.True(second.Updated >= 1, "version change must be reported as update, not a new tool");
        Assert.Equal(0, second.Added);

        var tool = Assert.Single(await client.ListToolsAsync(new ToolQuery { Text = "Rescan Plugin" }));
        Assert.Equal("2.0.0", tool.Version);
    }

    [Fact]
    public async Task Test07_Removed_Plugin_Becomes_Missing_And_Verify_Confirms()
    {
        var bundle = CreateBundle("removed", "Removed Plugin.vst3", "Removed Plugin", "WEN Test", "1.0.0");
        await using var client = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover,
            CapabilityNames.CapabilityVerify);

        await client.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "removed")));
        var tool = Assert.Single(await client.ListToolsAsync(new ToolQuery { Text = "Removed Plugin" }));
        Assert.Equal(ToolState.Active, tool.State);

        // 模拟"被卸载/移走"：直接把目录删掉
        Directory.Delete(bundle, recursive: true);

        var rescan = await client.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "removed")));
        Assert.True(rescan.Missing >= 1, "vanished plugin must be reported as missing");

        var afterScan = await client.GetToolAsync(tool.ToolId);
        Assert.Equal(ToolState.Missing, afterScan.State);
        // 记录不删除：身份保留，才能解释"这个插件去哪了"
        Assert.NotEmpty(afterScan.Locations);

        var verification = await client.VerifyToolsAsync([tool.ToolId]);
        var result = Assert.Single(verification);
        Assert.Equal(ToolState.Missing, result.State);
        Assert.Contains("不存在", result.Note);
    }

    [Fact]
    public async Task Test08_Library_Can_Read_Capability_Spec()
    {
        CreateBundle("library", "Library Plugin.vst3", "Library Plugin", "WEN Test", "1.3.0");
        await using var discoverer = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await discoverer.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "library")));

        // Library 只需要"读"，不需要"扫"：证明权限是分开的
        await using var library = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary, CapabilityNames.CapabilityRead);

        var catalog = await library.GetToolCatalogAsync(new ToolQuery { Kinds = [ToolKind.Vst3Plugin] });
        Assert.NotEmpty(catalog.Tools);

        var tool = catalog.Tools.First(t => t.Name == "Library Plugin");
        Assert.Equal("WEN Test", tool.Vendor);
        Assert.NotEmpty(tool.Locations);
        Assert.Contains(tool.Compatibility, c => c.StartsWith("format:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test09_Sound_Designer_Can_Plan_From_Catalog_Without_Guessing()
    {
        CreateBundle("designer", "Designer Plugin.vst3", "Designer Plugin", "WEN Test", "1.3.0");
        await using var discoverer = await CreateClientAsync(
            "wen.sound-designer", ApplicationKind.Daw,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await discoverer.DiscoverToolsAsync(ScopedScan(Path.Combine(_root, "designer")));

        await using var designer = await CreateClientAsync(
            "wen.sound-designer", ApplicationKind.Daw, CapabilityNames.CapabilityRead);

        // Sound Designer 的典型问题："这台机器上哪些插件能自动处理音频？"
        var catalog = await designer.GetToolCatalogAsync(new ToolQuery
        {
            Kinds = [ToolKind.Vst3Plugin],
            MaxRisk = RiskLevel.Normal,
        });

        Assert.NotEmpty(catalog.Tools);

        var tool = catalog.Tools.First();
        // 说明书必须直接回答"怎么用、能不能自动调、有什么限制"，不需要再猜
        Assert.NotEmpty(tool.Capabilities);
        Assert.All(tool.Capabilities, c => Assert.False(string.IsNullOrWhiteSpace(c.Category)));

        var audio = tool.Capabilities.First(c => c.CapabilityId == "process-audio");
        Assert.Equal(InvocationKind.PluginHost, audio.Invocation);
        Assert.Equal(VerificationLevel.Discovered, audio.Level);
        Assert.NotNull(audio.Limitation);
    }

    [Fact]
    public async Task Discovery_Requires_Explicit_Declaration()
    {
        await using var client = await CreateClientAsync(
            "wen.third-party", ApplicationKind.ThirdParty);

        var readDenied = await Assert.ThrowsAsync<PlatformCallException>(() => client.ListToolsAsync());
        Assert.Equal(ErrorCodes.CapabilityDenied, readDenied.Code);

        var discoverDenied = await Assert.ThrowsAsync<PlatformCallException>(
            () => client.DiscoverToolsAsync(ScopedScan(_root)));
        Assert.Equal(ErrorCodes.CapabilityDenied, discoverDenied.Code);
    }

    [Fact]
    public async Task Read_Only_Client_Cannot_Trigger_Discovery()
    {
        await using var client = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary, CapabilityNames.CapabilityRead);

        // 读得到说明书
        var catalog = await client.GetToolCatalogAsync();
        Assert.NotNull(catalog);

        // 但触发扫描要被拒
        var denied = await Assert.ThrowsAsync<PlatformCallException>(
            () => client.DiscoverToolsAsync(ScopedScan(_root)));
        Assert.Equal(ErrorCodes.CapabilityDenied, denied.Code);
    }

    [Fact]
    public async Task Unknown_Tool_Id_Returns_Tool_Not_Found()
    {
        await using var client = await CreateClientAsync(
            "wen.sound-library", ApplicationKind.SoundLibrary, CapabilityNames.CapabilityRead);

        var ex = await Assert.ThrowsAsync<PlatformCallException>(() => client.GetToolAsync("vst3-does-not-exist"));
        Assert.Equal(ErrorCodes.ToolNotFound, ex.Code);
    }
}
