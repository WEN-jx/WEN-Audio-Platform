using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Discovery;
using WEN.Audio.Storage;

namespace Unit;

/// <summary>
/// 本机能力发现（ADR-015）的单元测试。
///
/// 这些用例构造真实的文件系统夹具（真的 .vst3 bundle 目录、真的 PE 二进制），
/// 不用 mock：扫描器的价值就在于"读真实文件"，mock 掉就什么都没验证。
/// 不触碰本机真实插件目录——全部在临时目录里进行。
/// </summary>
public class ToolDiscoveryTests : IDisposable
{
    private readonly string _root;

    public ToolDiscoveryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wen-tool-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>本进程里一个带完整版本资源的真实 DLL，用作"插件二进制"。</summary>
    private static string SampleBinary => typeof(ToolDiscoveryTests).Assembly.Location;

    private string CreateVst3Bundle(
        string relativeBundle,
        string? name,
        string? vendor,
        string? version,
        string? cid,
        bool includeBinary = true)
    {
        var bundle = Path.Combine(_root, relativeBundle);
        var contents = Path.Combine(bundle, "Contents");
        var arch = Path.Combine(contents, "x86_64-win");
        Directory.CreateDirectory(arch);

        if (name is not null)
        {
            var moduleInfo = new JsonObject
            {
                ["Name"] = name,
                ["Vendor"] = vendor,
                ["Version"] = version,
                ["Classes"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["CID"] = cid,
                        ["Name"] = name,
                        ["Category"] = "Audio Module Class",
                        ["Sub Categories"] = new JsonArray { "Fx", "Dynamics" },
                    },
                },
            };
            File.WriteAllText(Path.Combine(contents, "moduleinfo.json"), moduleInfo.ToJsonString());
        }

        if (includeBinary)
        {
            File.Copy(SampleBinary, Path.Combine(arch, Path.GetFileName(bundle) + ".vst3"), overwrite: true);
        }

        return bundle;
    }

    private static ScanContext Context(bool deep = false, params string[] roots) => new()
    {
        Options = new DiscoveryOptions
        {
            StandardRootsEnabled = false,
            ScanRegistry = false,
            ScanPath = false,
            Vst3Roots = [],
            Vst2Roots = [],
            ModelRoots = [],
            PresetRoots = [],
            LibraryRoots = [],
            ExtraRoots = roots,
        },
        Deep = deep,
    };

    // ---------------- 身份 ----------------

    [Theory]
    [InlineData("Ozone 11", "Ozone")]
    [InlineData("Ozone 11 (x64)", "Ozone")]
    [InlineData("Studio One 6.1", "Studio One")]
    [InlineData("Kontakt 7", "Kontakt")]
    // 中缀版本号不规格化：产品名里带数字的太多（"RX 11 Audio Editor" 去掉 11 虽能提升
    // 跨版本稳定性，但也会把不同产品并成一条），这是刻意的保守取舍，见 ADR-015。
    [InlineData("iZotope RX 11 Audio Editor", "iZotope RX 11 Audio Editor")]
    [InlineData("WEN Sound Cleaner", "WEN Sound Cleaner")]
    public void Product_Name_Normalization_Strips_Version_And_Architecture(string raw, string expected) =>
        Assert.Equal(expected, ToolIdentity.NormalizeProductName(raw));

    [Fact]
    public void Application_Id_Survives_Version_Upgrade()
    {
        var before = ToolIdentity.ForApplication("Foo Editor 1.2", "WEN", null);
        var after = ToolIdentity.ForApplication("Foo Editor 1.3", "WEN", null);
        Assert.Equal(before, after);
    }

    [Fact]
    public void Application_Id_Differs_By_Vendor()
    {
        var a = ToolIdentity.ForApplication("Noise Tool", "Vendor A", null);
        var b = ToolIdentity.ForApplication("Noise Tool", "Vendor B", null);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Vst3_Id_Is_Path_Independent_When_Cid_Present()
    {
        const string cid = "5653543-1234-4abc-9def-001122334455";
        var first = ToolIdentity.ForVst3(cid, "Vendor", "Plugin", @"C:\VST3\A\Plugin.vst3");
        var second = ToolIdentity.ForVst3(cid, "Vendor", "Plugin", @"D:\VST3\B\Plugin.vst3");
        Assert.Equal(first, second);
    }

    [Fact]
    public void Vst3_Id_Falls_Back_To_Name_Then_Path()
    {
        var byName = ToolIdentity.ForVst3(null, "Vendor", "Plugin", @"C:\VST3\Plugin.vst3");
        var byPath = ToolIdentity.ForVst3(null, null, null, @"C:\VST3\Plugin.vst3");
        Assert.NotEqual(byName, byPath);
        Assert.StartsWith("vst3-", byName);
    }

    // ---------------- VST3 ----------------

    [Fact]
    public async Task Vst3_Scanner_Reads_Module_Manifest_And_Cross_Checks_Binary()
    {
        CreateVst3Bundle(@"VST3\WEN\WEN Test Comp.vst3", "WEN Audio Platform", "WEN", "1.3.0", Guid.NewGuid().ToString());

        var outcome = await new Vst3Scanner().ScanAsync(Context(false, Path.Combine(_root, "VST3")));

        var tool = Assert.Single(outcome.Tools);
        Assert.Equal("WEN Audio Platform", tool.Name);
        Assert.Equal("WEN", tool.Vendor);
        Assert.Equal(ToolKind.Vst3Plugin, tool.Kind);
        Assert.Equal(VerificationLevel.Verified, tool.Level);
        Assert.Equal("1.3.0", tool.Version);
        Assert.True(tool.Evidence?["moduleInfoPresent"]?.GetValue<bool>());
        Assert.Contains(tool.Capabilities, c => c.CapabilityId == "host-load");
        Assert.Contains(tool.Limitations, l => l.Contains("加载"));
    }

    [Fact]
    public async Task Vst3_Without_Manifest_Stays_Identified()
    {
        CreateVst3Bundle(@"VST3\NoManifest.vst3", null, null, null, null);

        var outcome = await new Vst3Scanner().ScanAsync(Context(false, Path.Combine(_root, "VST3")));

        var tool = Assert.Single(outcome.Tools);
        Assert.Equal(VerificationLevel.Identified, tool.Level);
        Assert.False(tool.Evidence?["moduleInfoPresent"]?.GetValue<bool>());
        Assert.Contains(tool.Limitations, l => l.Contains("moduleinfo.json"));
    }

    [Fact]
    public async Task Vst3_Never_Claims_Audio_Processing_Verified()
    {
        CreateVst3Bundle(@"VST3\Vendor\Deep.vst3", "Deep", "Vendor", "1.0", Guid.NewGuid().ToString());

        var outcome = await new Vst3Scanner().ScanAsync(Context(false, Path.Combine(_root, "VST3")));
        var tool = Assert.Single(outcome.Tools);

        // 这条断言是这次开发的核心纪律：没有宿主就不能说"能处理音频"。
        var process = Assert.Single(tool.Capabilities, c => c.CapabilityId == "process-audio");
        Assert.Equal(VerificationLevel.Discovered, process.Level);
        Assert.Equal(InvocationKind.PluginHost, process.Invocation);
        Assert.NotNull(process.Limitation);
    }

    [Fact]
    public async Task Vst3_Same_Plugin_In_Two_Folders_Merges_Into_One_With_Two_Locations()
    {
        var cid = Guid.NewGuid().ToString();
        CreateVst3Bundle(@"VST3A\Copy.vst3", "Copy", "Vendor", "1.0", cid);
        CreateVst3Bundle(@"VST3B\Copy.vst3", "Copy", "Vendor", "1.0", cid);

        var outcome = await new Vst3Scanner().ScanAsync(
            Context(false, Path.Combine(_root, "VST3A"), Path.Combine(_root, "VST3B")));

        var tool = Assert.Single(outcome.Tools);
        // 每个 bundle 贡献两条位置（bundle 目录 + 内部二进制），两份拷贝共四条
        Assert.Equal(2, tool.Locations.Count(l => l.Form == "bundle"));
        Assert.Equal(4, tool.Locations.Count);
    }

    // ---------------- VST2 ----------------

    [Fact]
    public async Task Vst2_Scanner_Only_Accepts_Dlls_With_Entry_Marker()
    {
        var directory = Path.Combine(_root, "VstPlugins");
        Directory.CreateDirectory(directory);

        var withMarker = Path.Combine(directory, "RealPlugin.dll");
        File.Copy(SampleBinary, withMarker);
        AppendMarker(withMarker, "VSTPluginMain");

        File.Copy(SampleBinary, Path.Combine(directory, "NotAPlugin.dll"));

        var outcome = await new Vst2Scanner().ScanAsync(Context(false, directory));

        var tool = Assert.Single(outcome.Tools);
        Assert.Equal(ToolKind.Vst2Plugin, tool.Kind);
        Assert.EndsWith("RealPlugin.dll", tool.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("export-name-ascii-scan", tool.Evidence?["detection"]?.GetValue<string>());
    }

    /// <summary>把标记追加到 DLL 末尾：PE 头不受影响，字节扫描能找到。</summary>
    private static void AppendMarker(string path, string marker)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
        var bytes = System.Text.Encoding.ASCII.GetBytes(marker);
        stream.Write(bytes, 0, bytes.Length);
    }

    // ---------------- 软件过滤 ----------------

    [Fact]
    public void Software_Filter_Rejects_Components_Patches_And_Updates()
    {
        var component = new Dictionary<string, object?> { ["SystemComponent"] = 1 };
        Assert.False(PcSoftwareScanner.IsRealProduct(component, "Some Runtime"));

        var patch = new Dictionary<string, object?> { ["ParentKeyName"] = "BaseProduct" };
        Assert.False(PcSoftwareScanner.IsRealProduct(patch, "Patch"));

        var update = new Dictionary<string, object?> { ["ReleaseType"] = "Security Update" };
        Assert.False(PcSoftwareScanner.IsRealProduct(update, "Something"));

        IReadOnlyDictionary<string, object?> noValues = new Dictionary<string, object?>();
        Assert.False(PcSoftwareScanner.IsRealProduct(noValues, "KB5031234"));
        Assert.False(PcSoftwareScanner.IsRealProduct(noValues, "Update for Office (KB123)"));

        Assert.True(PcSoftwareScanner.IsRealProduct(noValues, "Studio One 6"));
    }

    [Theory]
    [InlineData(@"""C:\Apps\Thing\thing.exe"",0", @"C:\Apps\Thing\thing.exe")]
    [InlineData(@"C:\Apps\Thing\thing.exe", @"C:\Apps\Thing\thing.exe")]
    [InlineData(@"""C:\Apps\Thing\thing.exe""", @"C:\Apps\Thing\thing.exe")]
    [InlineData(@"C:\Apps\Thing\icon.ico", null)]
    [InlineData(null, null)]
    public void Display_Icon_Parsing(string? icon, string? expected) =>
        Assert.Equal(expected, PcSoftwareScanner.ExtractExecutable(icon));

    // ---------------- 预设分组 ----------------

    [Fact]
    public async Task Preset_Scanner_Groups_By_Directory_Instead_Of_Per_File()
    {
        var root = Path.Combine(_root, "Presets");
        var product = Path.Combine(root, "Vendor", "Product");
        Directory.CreateDirectory(product);

        for (var i = 0; i < 25; i++)
        {
            File.WriteAllText(Path.Combine(product, $"preset-{i}.vstpreset"), "x");
        }

        var outcome = await new PresetScanner().ScanAsync(Context(deep: true, root));

        var tool = Assert.Single(outcome.Tools);
        Assert.Equal(25, tool.Evidence?["presetCount"]?.GetValue<int>());
        Assert.Equal(ToolKind.Preset, tool.Kind);
    }

    // ---------------- 存储 ----------------

    [Fact]
    public async Task Store_Upsert_Query_And_Missing_Keep_Identity()
    {
        var dir = Path.Combine(_root, "db");
        await using var db = new PlatformDatabase(StorageOptions.ForDirectory(dir));
        await db.InitializeAsync();

        var store = new CapabilityStore();
        var firstSeen = DateTimeOffset.UtcNow.AddDays(-3);

        var tool = new ToolRecord
        {
            ToolId = "vst3-test",
            Name = "Test Plugin",
            Kind = ToolKind.Vst3Plugin,
            Vendor = "Vendor",
            State = ToolState.Active,
            Level = VerificationLevel.Verified,
            FirstSeenAt = firstSeen,
            LastSeenAt = DateTimeOffset.UtcNow,
            Locations = [new ToolLocation { Path = @"C:\x.vst3", Form = "bundle", Exists = true }],
            Capabilities =
            [
                new ToolCapability
                {
                    CapabilityId = "presence",
                    Name = "存在性",
                    Category = "query",
                    Level = VerificationLevel.Verified,
                    Risk = RiskLevel.ReadOnly,
                },
            ],
        };

        await db.WriteAsync(ctx => store.UpsertAsync(ctx, tool));

        var loaded = await db.ReadAsync(conn => store.GetAsync(conn, "vst3-test"));
        Assert.NotNull(loaded);
        Assert.Equal("Test Plugin", loaded.Name);
        Assert.Equal(VerificationLevel.Verified, loaded.Level);
        Assert.Single(loaded.Locations);
        Assert.Single(loaded.Capabilities);

        // 查询按类型命中
        var hits = await db.ReadAsync(conn => store.QueryAsync(conn, new ToolQuery
        {
            Kinds = [ToolKind.Vst3Plugin],
            Text = "test",
        }));
        Assert.Single(hits);

        // 查不到的类型不返回
        var none = await db.ReadAsync(conn => store.QueryAsync(conn, new ToolQuery
        {
            Kinds = [ToolKind.CliTool],
        }));
        Assert.Empty(none);

        await db.WriteAsync(ctx => store.MarkMissingAsync(ctx, ["vst3-test"]));

        var missing = await db.ReadAsync(conn => store.GetAsync(conn, "vst3-test"));
        Assert.NotNull(missing);
        Assert.Equal(ToolState.Missing, missing.State);
        Assert.False(missing.Locations[0].Exists);
        // 身份与首次发现时间必须保留：卸载重装不该变成"新工具"
        Assert.Equal(firstSeen, missing.FirstSeenAt);
    }
}
