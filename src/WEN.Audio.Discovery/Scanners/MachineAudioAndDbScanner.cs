using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 扫描本机音频硬件驱动（ASIO）与本地声音资产数据库（WEN Sound Library / Sound Cleaner SQLite），
/// 补全 Platform 对“机器硬件”和“本机音频数据库”的感知能力。
/// </summary>
public sealed class MachineAudioAndDbScanner : IToolScanner
{
    public IReadOnlyList<ToolKind> Kinds => [ToolKind.SampleLibrary, ToolKind.Sdk];

    public string Name => "machine-audio-db";

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        var tools = new List<ToolRecord>();

        if (context.Options.ScanRegistry)
        {
            foreach (var view in new[] { RegistryViewKind.Registry64, RegistryViewKind.Registry32 })
            {
                foreach (var driverName in NativeRegistry.EnumSubKeys(RegistryHiveKind.LocalMachine, @"SOFTWARE\ASIO", view))
                {
                    var keyPath = $@"SOFTWARE\ASIO\{driverName}";
                    var vals = NativeRegistry.ReadValues(RegistryHiveKind.LocalMachine, keyPath, view);
                    var desc = vals.TryGetValue("Description", out var d) ? d : driverName;
                    var id = ToolIdentity.ForSdk($"asio-{driverName}");

                    if (tools.Any(t => t.ToolId == id)) continue;

                    tools.Add(new ToolRecord
                    {
                        ToolId = id,
                        Name = $"{desc} (ASIO)",
                        Kind = ToolKind.Sdk,
                        Vendor = driverName,
                        InstallPath = $@"HKLM\{keyPath}",
                        State = ToolState.Active,
                        Level = VerificationLevel.Discovered,
                        Capabilities =
                        [
                            new ToolCapability
                            {
                                CapabilityId = "audio-hardware-asio",
                                Name = "ASIO 硬件音频路由",
                                Description = $"本机已安装的 ASIO 声卡/音频驱动：{desc}",
                                Category = "audio-hardware",
                                Outputs = ["audio-stream"],
                                Invocation = InvocationKind.Library,
                                InvocationHint = driverName,
                            },
                        ],
                    });
                }
            }
        }

        if (context.Options.StandardRootsEnabled)
        {
            var dbCandidates = new (string Id, string Name, string Vendor, string Path)[]
            {
                (
                    "db-wen-sound-library-local",
                    "WEN Sound Library 资产库 (library.db)",
                    "WEN",
                    Path.Combine(DiscoveryOptions.LocalAppData, "WEN Sound Library", "data", "library.db")
                ),
                (
                    "db-wen-sound-cleaner",
                    "WEN Sound Cleaner 整理库 (wensoundcleaner.db)",
                    "WEN",
                    @"E:\项目\WEN Sound Cleaner\data\Database\wensoundcleaner.db"
                ),
            };

            foreach (var (id, name, vendor, dbPath) in dbCandidates)
            {
                if (!File.Exists(dbPath)) continue;
                var info = new FileInfo(dbPath);
                tools.Add(new ToolRecord
                {
                    ToolId = ToolIdentity.ForLibrary(id),
                    Name = name,
                    Kind = ToolKind.SampleLibrary,
                    Vendor = vendor,
                    InstallPath = dbPath,
                    State = ToolState.Active,
                    Level = VerificationLevel.Discovered,
                    Locations =
                    [
                        new ToolLocation
                        {
                            Path = dbPath,
                            Form = "sqlite-database",
                            Exists = true,
                            SizeBytes = info.Length,
                            Source = "local-database",
                            LastSeenAt = DateTimeOffset.UtcNow,
                        },
                    ],
                    Capabilities =
                    [
                        new ToolCapability
                        {
                            CapabilityId = "query-audio-database",
                            Name = "检索本地声音数据库",
                            Description = $"SQLite 声音资产库（{info.Length / (1024.0 * 1024.0):0.#} MB）",
                            Category = "database",
                            Outputs = ["json"],
                            Invocation = InvocationKind.FileInterface,
                            InvocationHint = dbPath,
                        },
                    ],
                });
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools });
    }
}
