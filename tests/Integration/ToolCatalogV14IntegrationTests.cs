using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace Integration;

/// <summary>
/// 1.4 新增协议面的端到端测试：扫描历史、音源库根目录、插件探测上报，
/// 以及"Library / Audio Bus / Sound Designer 三类消费者真的能读到需要的东西"。
///
/// 全部走真 Host + 真管道 + 真 SQLite + 真 SDK。
/// </summary>
[Collection("Integration")]
public class ToolCatalogV14IntegrationTests : IDisposable
{
    private readonly IntegrationHostFixture _fixture;
    private readonly string _root;

    public ToolCatalogV14IntegrationTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
        _root = Path.Combine(Path.GetTempPath(), $"wen-v14i-{Guid.CreateVersion7():N}");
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

    private async Task<(PlatformClient Client, string AppId)> ConnectAsync(
        string applicationId,
        ApplicationKind kind,
        params string[] declarations)
    {
        var appId = $"{applicationId}-{Guid.CreateVersion7():N}";
        var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = appId,
            DisplayName = applicationId,
            Version = ProtocolVersions.Host,
            Kind = kind,
            Capabilities = [Capability.Search],
            CapabilityDeclarations = declarations.Select(d => new CapabilityDeclaration { Name = d }).ToList(),
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });

        await client.ConnectAsync();
        return (client, appId);
    }

    private static string SampleBinary => typeof(ToolCatalogV14IntegrationTests).Assembly.Location;

    private string CreateBundle(string folder, string bundleName, string name, string vendor, string version)
    {
        var bundle = Path.Combine(_root, folder, bundleName);
        var contents = Path.Combine(bundle, "Contents");
        var arch = Path.Combine(contents, "x86_64-win");
        Directory.CreateDirectory(arch);

        var moduleInfo = new JsonObject
        {
            ["Name"] = name,
            ["Vendor"] = vendor,
            ["Version"] = version,
            ["Classes"] = new JsonArray { new JsonObject { ["CID"] = Guid.NewGuid().ToString(), ["Name"] = name } },
        };

        File.WriteAllText(Path.Combine(contents, "moduleinfo.json"), moduleInfo.ToJsonString());
        File.Copy(SampleBinary, Path.Combine(arch, bundleName), overwrite: true);
        return bundle;
    }

    private static DiscoveryRequest Scoped(string root, bool incremental = false) => new()
    {
        Kinds = [ToolKind.Vst3Plugin],
        RootsOnly = true,
        ExtraRoots = [root],
        Incremental = incremental,
    };

    [Fact]
    public async Task Scan_History_Exposes_Runs_And_Per_Run_Changes()
    {
        CreateBundle("history", "History Plugin.vst3", "History Plugin", "WEN Test", "1.0.0");
        var (client, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await using var _c = client;

        var run = await client.DiscoverToolsAsync(Scoped(Path.Combine(_root, "history")));

        var runs = await client.GetScanHistoryAsync(5);
        Assert.Contains(runs, r => r.RunId == run.RunId);

        var detail = await client.GetScanHistoryAsync(runId: run.RunId);
        var single = Assert.Single(detail);
        Assert.Contains(single.Changes, c => c.Kind == ScanChangeKind.Added && c.ToolName == "History Plugin");
    }

    [Fact]
    public async Task Library_Root_Management_Requires_Configure_Permission()
    {
        var libraryRoot = Path.Combine(_root, "MyLibraryRoot");
        Directory.CreateDirectory(libraryRoot);

        // 只有 read：能看，不能改
        var (reader, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead);
        await using var _r = reader;

        Assert.Empty(await reader.ListLibraryRootsAsync());

        var denied = await Assert.ThrowsAsync<PlatformCallException>(
            () => reader.AddLibraryRootAsync(libraryRoot, "主库"));
        Assert.Equal(ErrorCodes.CapabilityDenied, denied.Code);

        // 有 configure：可以加与删
        var (manager, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityConfigure);
        await using var _m = manager;

        var added = await manager.AddLibraryRootAsync(libraryRoot, "主库");
        Assert.Equal("主库", added.Label);

        var roots = await manager.ListLibraryRootsAsync();
        Assert.Contains(roots, r => r.Path.Equals(libraryRoot, StringComparison.OrdinalIgnoreCase));

        await manager.RemoveLibraryRootAsync(libraryRoot);
        Assert.DoesNotContain(await manager.ListLibraryRootsAsync(),
            r => r.Path.Equals(libraryRoot, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Plugin_Probe_Report_Raises_Level_And_Is_Visible_To_Other_Modules()
    {
        CreateBundle("probe", "Probe Plugin.vst3", "Probe Plugin", "WEN Test", "1.0.0");
        var (host, appId) = await ConnectAsync("wen.audio-bus", ApplicationKind.AudioBus,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover,
            CapabilityNames.CapabilityVerify);
        await using var _h = host;

        await host.DiscoverToolsAsync(Scoped(Path.Combine(_root, "probe")));
        var plugin = Assert.Single(await host.ListToolsAsync(new ToolQuery { Text = "Probe Plugin" }));
        Assert.Equal(ToolKind.Vst3Plugin, plugin.Kind);
        // 未被宿主探测前，无论识别到哪一步，都不该声称"能加载"
        Assert.True(plugin.Level < VerificationLevel.Invocable);

        var apply = await host.ReportPluginProbeAsync(new PluginProbeReport
        {
            ReportedBy = "spoofed-identity",
            ToolId = plugin.ToolId,
            Load = PluginLoadOutcome.Loaded,
            ParametersReadable = true,
            AudioProcessed = true,
            Notes = "loaded in isolated child process",
        });

        Assert.True(apply.Matched);
        Assert.Equal(plugin.ToolId, apply.ToolId);
        Assert.True(apply.Level > plugin.Level);

        var updated = await host.GetToolAsync(plugin.ToolId);
        Assert.Equal(VerificationLevel.Invocable, updated.Level);
        // 身份不能被客户端自报覆盖：备注里应该是会话里的应用 ID
        Assert.Contains(appId, updated.LastVerificationNote);
        Assert.DoesNotContain("spoofed-identity", updated.LastVerificationNote);

        // 另一个模块（Library）读到的是更新后的结果——说明书只有一份
        var (library, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead);
        await using var _l = library;

        var fromLibrary = await library.GetToolAsync(plugin.ToolId);
        Assert.Equal(VerificationLevel.Invocable, fromLibrary.Level);
        Assert.All(fromLibrary.Capabilities.Where(c => c.CapabilityId is "host-load" or "process-audio"),
            c => Assert.Equal(VerificationLevel.Invocable, c.Level));
    }

    [Fact]
    public async Task Probe_Report_Requires_Verify_Permission()
    {
        var (client, _) = await ConnectAsync("wen.third-party", ApplicationKind.ThirdParty,
            CapabilityNames.CapabilityRead);
        await using var _c = client;

        var denied = await Assert.ThrowsAsync<PlatformCallException>(() =>
            client.ReportPluginProbeAsync(new PluginProbeReport
            {
                ReportedBy = "x",
                ToolId = "vst3-whatever",
                Load = PluginLoadOutcome.Loaded,
            }));

        Assert.Equal(ErrorCodes.CapabilityDenied, denied.Code);
    }

    [Fact]
    public async Task Audio_Bus_Client_Can_Read_Plugin_Capabilities()
    {
        CreateBundle("bus", "Bus Plugin.vst3", "Bus Plugin", "WEN Test", "2.0.0");
        var (discoverer, _) = await ConnectAsync("wen.audio-bus", ApplicationKind.AudioBus,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await using var _d = discoverer;
        await discoverer.DiscoverToolsAsync(Scoped(Path.Combine(_root, "bus")));

        var (bus, _) = await ConnectAsync("wen.audio-bus", ApplicationKind.AudioBus,
            CapabilityNames.AudioDeviceRead, CapabilityNames.CapabilityRead);
        await using var _b = bus;

        var plugins = await bus.ListToolsAsync(new ToolQuery
        {
            Kinds = [ToolKind.Vst3Plugin],
            Text = "Bus Plugin",
        });

        var plugin = Assert.Single(plugins);
        var load = plugin.Capabilities.Single(c => c.CapabilityId == "host-load");
        Assert.Equal(InvocationKind.PluginHost, load.Invocation);
        Assert.Equal(VerificationLevel.Discovered, load.Level);
        Assert.Contains("vst3-host", load.ExternalDependencies);
        // 说明书必须明确"Platform 自己不会加载插件"，否则 Audio Bus 会以为有人替它做了
        Assert.Contains(load.DoesNotSupport, d => d.Contains("Platform"));
    }

    [Fact]
    public async Task Sound_Designer_Can_Pick_A_Tool_And_See_It_Is_Not_Ready()
    {
        CreateBundle("pick", "Pick Plugin.vst3", "Pick Plugin", "WEN Test", "1.0.0");
        var (discoverer, _) = await ConnectAsync("wen.sound-designer", ApplicationKind.Daw,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await using var _d = discoverer;
        await discoverer.DiscoverToolsAsync(Scoped(Path.Combine(_root, "pick")));

        var (designer, _) = await ConnectAsync("wen.sound-designer", ApplicationKind.Daw,
            CapabilityNames.CapabilityRead);
        await using var _s = designer;

        var catalog = await designer.GetToolCatalogAsync();

        // "能处理音频的工具"——按能力筛，而不是按名字猜
        var capable = catalog.Tools
            .Where(t => t.Capabilities.Any(c => c.CapabilityId == "process-audio"))
            .ToList();

        Assert.NotEmpty(capable);

        var pick = capable.Single(t => t.Name == "Pick Plugin");
        var audio = pick.Capabilities.Single(c => c.CapabilityId == "process-audio");

        // 关键断言：说明书要能让下游看出"这个还不可用"，而不是给个空白的"能用"
        Assert.Equal(VerificationLevel.Discovered, audio.Level);
        Assert.False(string.IsNullOrWhiteSpace(audio.Limitation));
        Assert.Contains(catalog.Caveats, c => c.Contains("插件"));
    }

    [Fact]
    public async Task Catalog_Update_Is_Visible_To_Clients_Without_Restart()
    {
        var bundle = CreateBundle("refresh", "Refresh Plugin.vst3", "Refresh Plugin", "WEN Test", "1.0.0");
        var (writer, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead, CapabilityNames.CapabilityDiscover);
        await using var _w = writer;

        await writer.DiscoverToolsAsync(Scoped(Path.Combine(_root, "refresh")));

        var (reader, _) = await ConnectAsync("wen.sound-library", ApplicationKind.SoundLibrary,
            CapabilityNames.CapabilityRead);
        await using var _r = reader;

        var before = Assert.Single(await reader.ListToolsAsync(new ToolQuery { Text = "Refresh Plugin" }));
        Assert.Equal("1.0.0", before.Version);

        // 就地升级
        var moduleInfoPath = Path.Combine(bundle, "Contents", "moduleinfo.json");
        var json = JsonNode.Parse(File.ReadAllText(moduleInfoPath))!.AsObject();
        json["Version"] = "9.9.9";
        File.WriteAllText(moduleInfoPath, json.ToJsonString());

        await writer.DiscoverToolsAsync(Scoped(Path.Combine(_root, "refresh")));

        var after = Assert.Single(await reader.ListToolsAsync(new ToolQuery { Text = "Refresh Plugin" }));
        Assert.Equal("9.9.9", after.Version);
        Assert.Equal(before.ToolId, after.ToolId); // 升级不换身份
    }
}
