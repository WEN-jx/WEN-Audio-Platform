# 源码快照 — Ecosystem 方案所需契约与入口（2026-12-03）

> 只读导出，未修改任何文件。

## 目录

| # | 文件 | 行数 | sha256 |
|---:|---|---:|---|
| 1 | `src/WEN.Audio.Contracts/PlatformModel.cs` | 110 | `018dfebcea14` |
| 2 | `src/WEN.Audio.Contracts/UniversalModel.cs` | 236 | `0e36646be801` |
| 3 | `src/WEN.Audio.Contracts/Enums.cs` | 226 | `8480f69fd775` |
| 4 | `tools/CatalogInspector/Program.cs` | 395 | `31180c19b415` |
| 5 | `src/WENSoundCleaner.Core/AppPaths.cs` | 137 | `7c7a5261c70c` |

---

# Platform 契约与工具入口（`E:\项目\platform` @ `d74c38c`）


## 1. `src/WEN.Audio.Contracts/PlatformModel.cs`

- 行数：110 ／ sha256(前12)：`018dfebcea14`
- 作用：应用注册/平台信息/兼容性结果：Ecosystem 的 ApplicationRegistry 就在这上面

```csharp
using System.Text.Json;

namespace WEN.Audio.Contracts;

/// <summary>版本常量（ADR-010）。</summary>
public static class SchemaVersions
{
    /// <summary>事件 Payload Schema 版本。</summary>
    public const string EventSchema = "1.0";

    /// <summary>资产对象 Schema 版本。</summary>
    public const string Asset = "1.0";

    /// <summary>任务对象 Schema 版本。</summary>
    public const string Task = "1.0";

    /// <summary>v1.1 通用领域事件 Payload Schema 版本。</summary>
    public const string DomainEvent = "1.1";

    /// <summary>v1.1 通用领域任务 Schema 版本。</summary>
    public const string DomainTask = "1.1";
}

/// <summary>应用注册请求（RegisterApplication）。</summary>
public sealed record ApplicationRegistration
{
    /// <summary>稳定应用 ID，如 "wen.sound-cleaner"。</summary>
    public required string ApplicationId { get; init; }

    public required string DisplayName { get; init; }

    public required string Version { get; init; }

    public required ApplicationKind Kind { get; init; }

    public IReadOnlyList<Capability> Capabilities { get; init; } = [];

    /// <summary>客户端协议版本（v1.1 起随注册上报，便于 Host 发现与审计）。</summary>
    public string? ProtocolVersion { get; init; }

    /// <summary>应用声明的业务域；Platform 只用于发现，不接管域内数据。</summary>
    public IReadOnlyList<DomainDeclaration> Domains { get; init; } = [];

    /// <summary>可扩展能力声明（v1.1+）；与枚举 Capabilities 合并使用。</summary>
    public IReadOnlyList<CapabilityDeclaration> CapabilityDeclarations { get; init; } = [];
}

/// <summary>注册结果：令牌 + 平台信息。</summary>
public sealed record RegistrationResult
{
    public required string Token { get; init; }
    public required PlatformInfo Platform { get; init; }
}

/// <summary>平台信息（GetPlatformInfo）。</summary>
public sealed record PlatformInfo
{
    public const string ProductName = "WEN Audio Platform";

    /// <summary>协议版本 MAJOR.MINOR。</summary>
    public required string ProtocolVersion { get; init; }

    /// <summary>契约包版本。</summary>
    public required string ContractVersion { get; init; }

    /// <summary>Host 程序集版本。</summary>
    public required string HostVersion { get; init; }

    /// <summary>客户端要求的最低协议版本（兼容矩阵依据）。</summary>
    public required string MinClientProtocolVersion { get; init; }

    public DateTimeOffset ServerTime { get; init; } = DateTimeOffset.UtcNow;

    public int ConnectedApplications { get; init; }

    public IReadOnlyList<string> SupportedMethods { get; init; } = [];

    /// <summary>v1.1 协议特性，用于客户端能力探测（不影响 1.0 字段）。</summary>
    public IReadOnlyList<string> ProtocolFeatures { get; init; } = [];

    public string DataDirectory { get; init; } = string.Empty;
}

/// <summary>兼容性检查结果（CheckCompatibility）。</summary>
public sealed record CompatibilityResult
{
    public required bool Compatible { get; init; }
    public string? Reason { get; init; }
    public required string ProtocolVersion { get; init; }
    public required string MinClientProtocolVersion { get; init; }
}

/// <summary>能力声明（GetApplicationCapabilities）。</summary>
public sealed record ApplicationCapabilities
{
    public required string ApplicationId { get; init; }
    public string? DisplayName { get; init; }
    public required ApplicationKind Kind { get; init; }
    public required IReadOnlyList<Capability> Capabilities { get; init; }
    public required string Version { get; init; }

    /// <summary>应用最近一次注册时上报的协议版本。</summary>
    public string? ProtocolVersion { get; init; }

    /// <summary>应用声明的业务域。</summary>
    public IReadOnlyList<DomainDeclaration> Domains { get; init; } = [];

    /// <summary>可扩展能力声明。</summary>
    public IReadOnlyList<CapabilityDeclaration> CapabilityDeclarations { get; init; } = [];
}
```


## 2. `src/WEN.Audio.Contracts/UniversalModel.cs`

- 行数：236 ／ sha256(前12)：`0e36646be801`
- 作用：域与扩展能力声明（CapabilityDeclaration / DomainDeclaration / ProtocolVersions）

```csharp
using System.Text.Json.Nodes;

namespace WEN.Audio.Contracts;

/// <summary>
/// 协议版本（ADR-010/ADR-011/ADR-012）。1.x 均为向后兼容的增量子版本：
/// 旧客户端仍可连接；新增能力通过方法/字段/特性发现，不改变既有线格式含义。
/// 1.2 增补：公共文件身份（BindAssetFile/MoveAssetFile/ListAssetFiles/GetAssetFileByPath）
/// 与事件投递失败可见性（GetDeliveryFailures）。
/// </summary>
public static class ProtocolVersions
{
    /// <summary>当前 Host 协议版本。</summary>
    public const string Current = "1.4";

    /// <summary>Host 仍接受的最低客户端协议版本。</summary>
    public const string MinClient = "1.0";

    /// <summary>契约包版本。</summary>
    public const string Contract = "1.4";

    /// <summary>
    /// Host 实现版本。与协议版本同号推进，但语义不同：
    /// 协议版本决定线格式兼容，实现版本只用于排障与日志核对。
    /// </summary>
    public const string Host = "1.4.0";
}

/// <summary>协议特性名（GetPlatformInfo.ProtocolFeatures），用于客户端能力探测。</summary>
public static class ProtocolFeatures
{
    public const string ApplicationDomains = "application-domains";
    public const string CapabilityDeclarations = "capability-declarations";
    public const string ObjectReferences = "object-references";
    public const string DomainEvents = "domain-events";
    public const string DomainTasks = "domain-tasks";
    public const string AudioBus = "audio-bus";

    /// <summary>公共文件身份：Asset ← FileId → LocationId 映射与迁移保身份（v1.2）。</summary>
    public const string FileIdentity = "file-identity";

    /// <summary>事件投递失败可查（GetDeliveryFailures），用于离线对账（v1.2）。</summary>
    public const string DeliveryTracking = "delivery-tracking";

    /// <summary>本机能力说明书：发现/登记/验证/导出（v1.3）。</summary>
    public const string CapabilityCatalog = "capability-catalog";

    /// <summary>插件发现（VST3 / VST2）与插件级验证分级（v1.3）。</summary>
    public const string PluginDiscovery = "plugin-discovery";

    /// <summary>可单独触发的能力验证（VerifyTools）与验证等级（v1.3）。</summary>
    public const string ToolVerification = "tool-verification";

    /// <summary>增量扫描与扫描历史（GetScanHistory）（v1.4）。</summary>
    public const string IncrementalScan = "incremental-scan";

    /// <summary>音源库根目录管理（List/Add/RemoveLibraryRoot）（v1.4）。</summary>
    public const string LibraryRoots = "library-roots";

    /// <summary>插件探测结果上报（ReportPluginProbe）——由具备宿主能力的产品上报（v1.4）。</summary>
    public const string PluginProbe = "plugin-probe";

    public static readonly IReadOnlyList<string> All =
    [
        ApplicationDomains,
        CapabilityDeclarations,
        ObjectReferences,
        DomainEvents,
        DomainTasks,
        AudioBus,
        FileIdentity,
        DeliveryTracking,
        CapabilityCatalog,
        PluginDiscovery,
        ToolVerification,
        IncrementalScan,
        LibraryRoots,
        PluginProbe,
    ];
}

/// <summary>
/// 公共域命名空间。域是身份边界，不是业务数据容器：
/// Platform 只传递域内对象的引用，不接管对象数据。
/// </summary>
public static class PlatformDomains
{
    /// <summary>Cleaner / Library 共用的音频资产域。</summary>
    public const string Asset = "wen.audio.asset";

    /// <summary>Audio Bus 的设备/会话/路由/快照域（不使用 Sound Asset ID）。</summary>
    public const string AudioBus = "wen.audio.bus";
}

/// <summary>各域常用对象类型；域可以声明自己的扩展类型。</summary>
public static class PlatformObjectTypes
{
    // wen.audio.asset
    public const string Asset = "Asset";
    public const string Library = "Library";
    public const string Folder = "Folder";

    // wen.audio.bus
    public const string AudioDevice = "Device";
    public const string AudioSession = "Session";
    public const string AudioRouting = "Routing";
    public const string AudioSnapshot = "Snapshot";
}

/// <summary>
/// 通用能力声明名。v1.1 起，域能力使用可扩展字符串声明；
/// v1.0 的 <see cref="Capability"/> 枚举继续保留，二者在授权时按“或”合并。
/// </summary>
public static class CapabilityNames
{
    public const string PublishEvent = "platform.event.publish";
    public const string TaskInitiator = "platform.task.initiate";
    public const string TaskExecutor = "platform.task.execute";

    public const string AudioDeviceRead = "audio.device.read";
    public const string AudioDeviceControl = "audio.device.control";
    public const string AudioSessionRead = "audio.session.read";
    public const string AudioSessionControl = "audio.session.control";
    public const string AudioRoutingRead = "audio.routing.read";
    public const string AudioRoutingWrite = "audio.routing.write";
    public const string AudioSnapshotRead = "audio.snapshot.read";
    public const string AudioSnapshotManage = "audio.snapshot.manage";

    /// <summary>读取本机能力说明书（Library / Sound Designer 的常规权限）。</summary>
    public const string CapabilityRead = "platform.capability.read";

    /// <summary>触发本机能力扫描（会遍历注册表与插件目录，属较重操作）。</summary>
    public const string CapabilityDiscover = "platform.capability.discover";

    /// <summary>触发能力验证（可能启动被验证的程序）。</summary>
    public const string CapabilityVerify = "platform.capability.verify";

    /// <summary>管理扫描配置（增删音源库根目录）。</summary>
    public const string CapabilityConfigure = "platform.capability.configure";
}

/// <summary>
/// 应用能力声明（可扩展字符串形式）。适合新域和未来 WEN 软件，
/// 不要求每增加一种能力就修改公共枚举。
/// </summary>
public sealed record CapabilityDeclaration
{
    /// <summary>规范能力名，如 "audio.device.control"。</summary>
    public required string Name { get; init; }

    /// <summary>能力语义版本。</summary>
    public string Version { get; init; } = "1.0";

    public string? Description { get; init; }
}

/// <summary>
/// 应用声明的业务域。Platform 用它做发现和边界说明，不复制域内业务数据。
/// </summary>
public sealed record DomainDeclaration
{
    /// <summary>域命名空间，如 "wen.audio.asset" / "wen.audio.bus"。</summary>
    public required string Domain { get; init; }

    /// <summary>该应用在此域中拥有/处理的对象类型。</summary>
    public IReadOnlyList<string> ObjectTypes { get; init; } = [];

    public string Version { get; init; } = "1.0";
}

/// <summary>
/// 跨域对象引用。它是“身份指针”，不是对象数据副本：
/// Platform 不要求 Audio Bus 使用 Asset ID，也不把设备/会话强行映射为 Asset。
/// </summary>
public sealed record PlatformObjectRef
{
    public required string Domain { get; init; }

    public required string Type { get; init; }

    public required string Id { get; init; }

    /// <summary>对象权威应用（可空：公共/平台对象）。</summary>
    public string? ApplicationId { get; init; }

    public string? DisplayName { get; init; }

    /// <summary>可选展示/路由元数据；权威数据仍在所属应用。</summary>
    public JsonObject? Metadata { get; init; }
}

/// <summary>
/// 通用领域事件发布请求（PublishDomainEvent）。
/// 事件身份由 EventEnvelope 承载；本请求只描述业务语义。
/// </summary>
public sealed record DomainEventPublishRequest
{
    /// <summary>事件所属域，如 "wen.audio.bus"。</summary>
    public required string Domain { get; init; }

    /// <summary>稳定事件名，如 "audio-bus.device-added"。</summary>
    public required string EventName { get; init; }

    /// <summary>事件主体（可选）。</summary>
    public PlatformObjectRef? Subject { get; init; }

    /// <summary>其他相关对象引用。</summary>
    public IReadOnlyList<PlatformObjectRef> Objects { get; init; } = [];

    public required JsonObject Payload { get; init; }

    public string? CorrelationId { get; init; }

    public string? CausationId { get; init; }

    public string? TaskId { get; init; }

    /// <summary>可选幂等键；相同键重复发布返回既有事件，不重复追加。</summary>
    public string? IdempotencyKey { get; init; }
}

/// <summary>
/// 通用任务对象变更。资产域仍可使用强类型 <see cref="TaskAssetChange"/>;
/// Audio Bus 等域使用本类型，避免把设备/会话/路由映射成 Asset ID。
/// </summary>
public sealed record TaskObjectChange
{
    public required PlatformObjectRef Object { get; init; }

    /// <summary>变更类型，如 "created" / "updated" / "removed" / "applied"。</summary>
    public required string ChangeKind { get; init; }

    public JsonObject? Before { get; init; }

    public JsonObject? After { get; init; }
}
```


## 3. `src/WEN.Audio.Contracts/Enums.cs`

- 行数：226 ／ sha256(前12)：`8480f69fd775`
- 作用：ApplicationKind / ToolKind / 验证与风险等级等全部枚举

```csharp
namespace WEN.Audio.Contracts;

/// <summary>资产状态（Platform 公共状态机，宪法 4.5）。</summary>
public enum AssetState
{
    /// <summary>可用：至少一个位置已验证存在。</summary>
    Available = 0,

    /// <summary>缺失：所有已知位置均不存在（未确认删除）。</summary>
    Missing = 1,

    /// <summary>已移动：位置已更新为新路径。</summary>
    Moved = 2,

    /// <summary>待验证：路径/内容匹配不确定，禁止错误合并（宪法 4.1）。</summary>
    PendingVerification = 3,

    /// <summary>已删除（经授权、可追溯的删除记录，非物理文件必然消失）。</summary>
    Deleted = 4,

    /// <summary>已恢复。</summary>
    Restored = 5,

    /// <summary>已知存在但未建立完整索引。</summary>
    Unindexed = 6,

    /// <summary>所在卷当前离线（硬盘未连接不得判 Deleted）。</summary>
    OfflineVolume = 7,

    /// <summary>冲突：多个来源给出不一致信息，需人工/应用裁决。</summary>
    Conflict = 8,
}

/// <summary>内容哈希计算状态（宪法 4.2）。</summary>
public enum HashStatus
{
    Pending = 0,
    Computing = 1,
    Computed = 2,
    Failed = 3,
}

public enum HashAlgorithm
{
    Sha256 = 0,
}

/// <summary>元数据字段来源与写入所有权（宪法 5.1）。</summary>
public enum MetadataSource
{
    Embedded = 0,   // 音频文件内嵌
    Cleaner = 1,    // Cleaner 扫描/整理产出
    User = 2,       // 用户手动确认
    Imported = 3,   // 外部导入（含 UCS 目录等）
    Ai = 4,         // AI 推断（必须可识别，不得冒充用户确认）
    Platform = 5,   // 平台内部维护
}

public enum LocationState
{
    Active = 0,
    Stale = 1,
    OfflineVolume = 2,
}

/// <summary>
/// 资产-文件映射行状态（ADR-012）。一个 FileId 在迁移过程中会留下多行：
/// 只有一行是 Active（当前位置），其余是历史位置，用于"文件去哪了"的追溯与恢复。
/// </summary>
public enum AssetFileState
{
    /// <summary>当前位置，文件中确实存在。</summary>
    Active = 0,

    /// <summary>路径已知但文件缺失（磁盘离线或被人为删除）。身份保留，不得据此删除资产。</summary>
    Missing = 1,

    /// <summary>历史位置：文件已迁往别处，该行仅用于追溯。</summary>
    Superseded = 2,

    /// <summary>所在卷离线（盘未插），与缺失区分开。</summary>
    OfflineVolume = 3,
}

/// <summary>资产版本变化原因（区分路径/元数据/内容变化，宪法 4.3）。</summary>
public enum VersionChangeReason
{
    Initial = 0,
    ContentChanged = 1,
    MetadataChanged = 2,
    PathChanged = 3,
    Derived = 4,
    Restored = 5,
}

public enum RelationshipKind
{
    VersionOf = 0,
    DerivedFrom = 1,
    DuplicateOf = 2,
    AlternateOf = 3,
    PartOf = 4,
    RelatedTo = 5,
}

/// <summary>应用种类。</summary>
public enum ApplicationKind
{
    SoundCleaner = 0,
    SoundLibrary = 1,
    Daw = 2,
    Plugin = 3,
    VideoEditor = 4,
    ThirdParty = 5,
    Tool = 6,

    /// <summary>Windows 音频设备/会话/路由控制器（v1.1）。</summary>
    AudioBus = 7,
}

/// <summary>应用能力发现（宪法 8.4）。</summary>
public enum Capability
{
    Scan = 0,
    Organize = 1,
    Move = 2,
    Rename = 3,
    Restore = 4,
    Hash = 5,
    Search = 6,
    Preview = 7,
    Tag = 8,
    Publish = 9,
    AssetManagement = 10,
    Resolve = 11,
    ImportPlace = 12,
    TimelineRead = 13,
    TimelineWrite = 14,
}

/// <summary>任务生命周期状态（宪法 7.2）。</summary>
public enum TaskStatus
{
    Created = 0,
    Pending = 1,
    Accepted = 2,
    Running = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6,
    WaitingForUser = 7,
    Interrupted = 8,
    Recoverable = 9,
}

public enum TaskType
{
    OrganizeLibrary = 0,
    RenameAsset = 1,
    MoveAsset = 2,
    HashAsset = 3,
    RestoreAsset = 4,
    MetadataUpdate = 5,
    Custom = 99,

    /// <summary>v1.1 通用领域任务；具体语义由 TaskName 定义（如 audio-bus.capture-snapshot）。</summary>
    DomainTask = 100,
}

public enum OperationStatus
{
    Started = 0,
    Completed = 1,
    Failed = 2,
    Aborted = 3,
}

public enum OperationType
{
    Scan = 0,
    Hash = 1,
    Move = 2,
    Rename = 3,
    Delete = 4,
    Restore = 5,
    Organize = 6,
    MetadataUpdate = 7,
    Custom = 99,
}

/// <summary>公共事件类型（宪法 6.2）。</summary>
public enum EventType
{
    AssetCreated = 0,
    AssetMoved = 1,
    AssetRenamed = 2,
    AssetDeleted = 3,
    AssetRestored = 4,
    AssetMetadataChanged = 5,
    AssetHashUpdated = 6,
    AssetVersionCreated = 7,
    AssetRelationshipCreated = 8,
    FolderChanged = 9,
    LibraryChanged = 10,
    OperationStarted = 11,
    OperationCompleted = 12,
    OperationFailed = 13,
    TaskCreated = 14,
    TaskAccepted = 15,
    TaskCompleted = 16,
    TaskFailed = 17,
    TaskCancelled = 18,

    /// <summary>v1.1 通用领域事件；具体语义由 EventName + Domain + Subject 定义。</summary>
    DomainEvent = 100,
}

/// <summary>客户端连接状态（用于 UI 规范，宪法第十二部分）。</summary>
public enum ConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Unavailable = 4,
}
```


## 4. `tools/CatalogInspector/Program.cs`

- 行数：395 ／ sha256(前12)：`31180c19b415`
- 作用：CLI 入口：要加 ecosystem 子命令，必须知道现有参数与输出风格

```csharp
using System.Text;
using System.Text.Json;
using WEN.Audio.Contracts;
using WEN.Audio.Discovery;
using WEN.Audio.Storage;

namespace CatalogInspector;

/// <summary>
/// 本机能力说明书检查器（命令行）。
///
/// 用途：不启动 Host、不连管道，直接跑一遍发现流程，把结果打成人类可读的报表，
/// 并可导出机器可读的 JSON 目录。它既是运维工具，也是验收测试的取证手段。
///
/// 用法：
///   CatalogInspector scan [--deep] [--probe] [--data &lt;dir&gt;] [--json &lt;file&gt;] [--root &lt;dir&gt;] [--kind &lt;kind&gt;]
///   CatalogInspector list [--data &lt;dir&gt;] [--kind &lt;kind&gt;] [--text &lt;text&gt;]
///   CatalogInspector verify [--data &lt;dir&gt;] [--probe] [--id &lt;toolId&gt;]
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // 输出含中文，且常被重定向到文件：统一 UTF-8，避免控制台代码页把书名号/破折号变成乱码。
        Console.OutputEncoding = Encoding.UTF8;

        // --help / -h 出现在任何位置都只打用法：
        // 之前写成只看第一个参数，导致 `scan --help` 真的跑了一轮扫描并写盘。
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help" or "help"))
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        var command = args[0];
        var options = Parse(args.Skip(1).ToArray());
        var dataDir = options.GetValueOrDefault("data")
                      ?? Path.Combine(Path.GetTempPath(), "wen-catalog-inspector");

        await using var database = new PlatformDatabase(StorageOptions.ForDirectory(dataDir));
        await database.InitializeAsync();

        var catalog = new CapabilityCatalog(database);

        return command switch
        {
            "scan" => await ScanAsync(catalog, database, options),
            "list" => await ListAsync(catalog, options),
            "verify" => await VerifyAsync(catalog, options),
            "history" => await HistoryAsync(catalog, options),
            "library" => await LibraryAsync(catalog, options),
            "diag" => Diag(),
            _ => Unknown(command),
        };
    }

    /// <summary>
    /// 诊断：逐个探查扫描器的"地基"是否可用（注册表键、标准目录是否可读）。
    /// 发现结果为 0 时，先看这里——能立刻区分"机器上真没有"和"我们读不到"。
    /// </summary>
    private static int Diag()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        Console.WriteLine("== registry ==");
        foreach (var (hive, view, label) in new[]
                 {
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry64, "HKLM x64"),
                     (RegistryHiveKind.LocalMachine, RegistryViewKind.Registry32, "HKLM x86"),
                     (RegistryHiveKind.CurrentUser, RegistryViewKind.Registry64, "HKCU"),
                 })
        {
            var exists = NativeRegistry.KeyExists(hive, uninstall, view);
            var count = NativeRegistry.EnumSubKeys(hive, uninstall, view).Count;
            Console.WriteLine($"  {label,-10} Uninstall key exists={exists} subkeys={count}");
        }

        var vst = NativeRegistry.ReadValues(RegistryHiveKind.LocalMachine, @"SOFTWARE\VST", RegistryViewKind.Registry32);
        Console.WriteLine($"  HKLM x86   SOFTWARE\\VST values={vst.Count}");

        Console.WriteLine();
        Console.WriteLine("== roots ==");
        foreach (var (label, roots) in new (string, IReadOnlyList<string>)[]
                 {
                     ("vst3", DiscoveryOptions.DefaultVst3Roots()),
                     ("vst2", DiscoveryOptions.DefaultVst2Roots()),
                     ("models", DiscoveryOptions.DefaultModelRoots()),
                     ("presets", DiscoveryOptions.DefaultPresetRoots()),
                     ("libraries", DiscoveryOptions.DefaultLibraryRoots()),
                 })
        {
            foreach (var root in roots)
            {
                var exists = Directory.Exists(root);
                var entries = 0;
                if (exists)
                {
                    try
                    {
                        entries = Directory.EnumerateFileSystemEntries(root).Count();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        entries = -1;
                    }
                }

                Console.WriteLine($"  {label,-10} {(exists ? "ok " : "no ")} entries={entries,5}  {root}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"  PATH entries outside Windows: {CountPathEntries()}");

        return 0;
    }

    private static int CountPathEntries()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 2 && !p.Contains('%'))
            .Where(p => !p.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
            .Count(Directory.Exists);
    }

    private static async Task<int> ScanAsync(
        CapabilityCatalog catalog, PlatformDatabase database, Dictionary<string, string?> options)
    {
        var kinds = options.TryGetValue("kind", out var kindText) && kindText is not null
            ? ParseKinds(kindText)
            : [];

        var request = new DiscoveryRequest
        {
            Kinds = kinds,
            Deep = options.ContainsKey("deep"),
            AllowProcessProbe = options.ContainsKey("probe"),
            ExtraRoots = options.TryGetValue("root", out var root) && root is not null ? [root] : [],
            RootsOnly = options.ContainsKey("root"),
            Incremental = !options.ContainsKey("full"),
        };

        Console.WriteLine($"[scan] data={database.Options.DataDirectory}");
        Console.WriteLine($"[scan] kinds={(kinds.Count == 0 ? "all" : string.Join(",", kinds))} " +
                          $"deep={request.Deep} probe={request.AllowProcessProbe} " +
                          $"rootsOnly={request.RootsOnly} incremental={request.Incremental}");

        var summary = await catalog.DiscoverAsync(request);

        Console.WriteLine();
        Console.WriteLine($"run:      {summary.RunId}");
        Console.WriteLine($"found:    {summary.TotalFound}");
        Console.WriteLine($"added:    {summary.Added}   updated: {summary.Updated}   unchanged: {summary.Unchanged}   " +
                          $"missing: {summary.Missing}   moved: {summary.Moved}   restored: {summary.Restored}");

        if (summary.SkippedScopes.Count > 0)
        {
            Console.WriteLine($"skipped:  {summary.SkippedScopes.Count} unchanged scope(s)");
            foreach (var scope in summary.SkippedScopes.Take(8))
            {
                Console.WriteLine($"  - {scope}");
            }
        }
        Console.WriteLine($"elapsed:  {summary.ElapsedMilliseconds} ms");

        if (summary.ByKind.Count > 0)
        {
            Console.WriteLine("by kind:");
            foreach (var (kind, count) in summary.ByKind.OrderByDescending(k => k.Value))
            {
                Console.WriteLine($"  {kind,-18} {count,5}");
            }
        }

        if (summary.Errors.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"non-fatal issues ({summary.Errors.Count}):");
            foreach (var error in summary.Errors.Take(20))
            {
                Console.WriteLine($"  - {error}");
            }

            if (summary.Errors.Count > 20)
            {
                Console.WriteLine($"  ... {summary.Errors.Count - 20} more");
            }
        }

        var document = await catalog.ExportAsync(new ToolQuery { Limit = 5000 });
        Console.WriteLine();
        Console.WriteLine($"catalog: {document.ToolCount} tools, schema {document.SchemaVersion}, host {document.HostVersion}");
        Console.WriteLine("verification levels:");
        foreach (var level in Enum.GetValues<VerificationLevel>())
        {
            var count = document.Tools.Count(t => t.Level == level);
            if (count > 0)
            {
                Console.WriteLine($"  {level,-14} {count,5}");
            }
        }

        if (options.TryGetValue("json", out var jsonPath) && jsonPath is not null)
        {
            var json = JsonSerializer.Serialize(document, JsonDefaults.Indented);
            await File.WriteAllTextAsync(jsonPath, json, new UTF8Encoding(false));
            Console.WriteLine($"written: {jsonPath}");
        }

        return 0;
    }

    private static async Task<int> ListAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var query = new ToolQuery
        {
            Kinds = options.TryGetValue("kind", out var kindText) && kindText is not null
                ? ParseKinds(kindText)
                : [],
            Text = options.GetValueOrDefault("text"),
            Limit = 500,
        };

        var tools = await catalog.ListAsync(query);
        Console.WriteLine($"{tools.Count} tool(s)");

        foreach (var group in tools.GroupBy(t => t.Kind).OrderBy(g => g.Key))
        {
            Console.WriteLine();
            Console.WriteLine($"== {group.Key} ({group.Count()}) ==");
            foreach (var tool in group.Take(30))
            {
                var vendor = string.IsNullOrWhiteSpace(tool.Vendor) ? "-" : tool.Vendor;
                Console.WriteLine($"  {tool.Level,-14} {tool.State,-9} {Truncate(tool.Name, 44),-44} {Truncate(vendor, 22),-22} {tool.Version}");
            }

            if (group.Count() > 30)
            {
                Console.WriteLine($"  ... {group.Count() - 30} more");
            }
        }

        return 0;
    }

    private static async Task<int> VerifyAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var ids = options.TryGetValue("id", out var id) && id is not null ? new[] { id } : null;
        var results = await catalog.VerifyAsync(ids, options.ContainsKey("probe"));

        Console.WriteLine($"{results.Count} tool(s) verified; {results.Count(r => r.Changed)} changed");
        foreach (var result in results.Where(r => r.Changed).Take(40))
        {
            Console.WriteLine($"  {result.Name}: {result.PreviousLevel} -> {result.Level} ({result.State}) — {result.Note}");
        }

        return 0;
    }

    private static IReadOnlyList<ToolKind> ParseKinds(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => Enum.TryParse<ToolKind>(t, ignoreCase: true, out var kind) ? kind : (ToolKind?)null)
            .Where(k => k is not null)
            .Select(k => k!.Value)
            .ToList();

    private static Dictionary<string, string?> Parse(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = args[++i];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static async Task<int> HistoryAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        var limit = options.TryGetValue("limit", out var text) && int.TryParse(text, out var parsed) ? parsed : 8;
        var runId = options.GetValueOrDefault("run");
        var runs = await catalog.GetScanHistoryAsync(limit, runId);

        if (runs.Count == 0)
        {
            Console.WriteLine("no scan history");
            return 0;
        }

        foreach (var run in runs)
        {
            Console.WriteLine($"{run.RunId}  {run.CompletedAt:yyyy-MM-dd HH:mm:ss}  {run.ElapsedMilliseconds} ms" +
                              $"  incremental={run.Incremental}");
            Console.WriteLine($"  found={run.TotalFound} added={run.Added} updated={run.Updated} " +
                              $"moved={run.Moved} missing={run.Missing} unchanged={run.Unchanged}");

            if (run.SkippedScopes.Count > 0)
            {
                Console.WriteLine($"  skipped {run.SkippedScopes.Count} scope(s)");
            }

            foreach (var change in run.Changes.Take(20))
            {
                Console.WriteLine($"   · {change.Kind,-8} {change.ToolName} — {change.Detail}");
            }

            if (run.Changes.Count > 20)
            {
                Console.WriteLine($"   ... {run.Changes.Count - 20} more change(s)");
            }
        }

        return 0;
    }

    private static async Task<int> LibraryAsync(CapabilityCatalog catalog, Dictionary<string, string?> options)
    {
        if (options.TryGetValue("add", out var addPath) && addPath is not null)
        {
            var label = options.GetValueOrDefault("label");
            var added = await catalog.AddLibraryRootAsync(addPath, label);
            Console.WriteLine($"added: {added.Path} (label={added.Label ?? "-"})");
        }
        else if (options.TryGetValue("remove", out var removePath) && removePath is not null)
        {
            var removed = await catalog.RemoveLibraryRootAsync(removePath);
            Console.WriteLine(removed ? $"removed: {removePath}" : $"not found: {removePath}");
        }

        var roots = await catalog.ListLibraryRootsAsync();
        Console.WriteLine($"library roots: {roots.Count}");
        foreach (var root in roots)
        {
            Console.WriteLine($"  {root.Path}  source={root.Source} available={root.IsAvailable}");
        }

        // 探测候选（只列，不写库）：告诉用户"还有哪些目录看起来像音源库"
        var candidates = CapabilityCatalog.ProbeLibraryCandidates();
        var known = roots.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = candidates.Where(c => !known.Contains(c)).ToList();

        if (unknown.Count > 0)
        {
            Console.WriteLine($"candidate(s) not yet registered ({unknown.Count}):");
            foreach (var candidate in unknown.Take(10))
            {
                Console.WriteLine($"  ? {candidate}");
            }
        }

        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"unknown command '{command}'");
        Console.WriteLine(Usage);
        return 1;
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";

    private const string Usage = """
        WEN Audio Platform — 本机能力说明书检查器

          scan    [--deep] [--probe] [--data <dir>] [--json <file>] [--root <dir>] [--kind <kind>]
          list    [--data <dir>] [--kind <kind>] [--text <text>]
          verify  [--data <dir>] [--probe] [--id <toolId>]
          history [--data <dir>] [--limit <n>] [--run <runId>]
          library [--data <dir>] [--add <dir>] [--label <text>] [--remove <dir>]
          diag

        --deep    深度扫描（含预设/音源库，慢）
        --probe   允许执行 `<tool> --version` 探测（会启动本机程序，默认关闭）
        --root    只扫指定目录（不读注册表、不扫标准安装位置）
        --kind    application | vst3plugin | vst2plugin | samplelibrary | sampledirectory | preset | localmodel | clitool | sdk
        --full    关闭增量（强制全量重扫）
        """;
}
```


---

# Cleaner 路径规划（`E:\项目\WEN Sound Cleaner\src` @ `6b19709`）


## 5. `src/WENSoundCleaner.Core/AppPaths.cs`

- 行数：137 ／ sha256(前12)：`7c7a5261c70c`
- 作用：数据根是 const、无覆盖入口——跨机器通用性的关键点

```csharp
namespace WENSoundCleaner.Core;

/// <summary>
/// 应用的路径规划。
///
/// 本项目的【程序代码】与【程序数据】是完全分离的：
///   程序代码：E:\WorkBuddy Ai\SoundCleaner\
///   程序数据：E:\WEN Sound Cleaner Data\
///
/// 数据目录放在 E 盘而不是 C 盘，避免占用系统盘空间。
/// </summary>
public sealed class AppPaths
{
    /// <summary>默认的数据根目录。</summary>
    public const string DefaultDataRoot = @"E:\WEN Sound Cleaner Data";

    /// <summary>指向真实数据目录的默认实例。</summary>
    public static AppPaths Default { get; } = new(DefaultDataRoot);

    /// <summary>
    /// 用指定的数据根目录创建路径规划。
    /// 测试时可以传入临时目录，从而不碰真实数据。
    /// </summary>
    public AppPaths(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            throw new ArgumentException("数据根目录不能为空。", nameof(dataRoot));
        }

        DataRoot = dataRoot;
    }

    /// <summary>数据根目录。</summary>
    public string DataRoot { get; }

    /// <summary>数据库目录。</summary>
    public string DatabaseDirectory => Path.Combine(DataRoot, "Database");

    /// <summary>数据库文件完整路径。</summary>
    public string DatabaseFile => Path.Combine(DatabaseDirectory, "wensoundcleaner.db");

    /// <summary>日志目录（Stage 2 仅建立目录，功能后续实现）。</summary>
    public string LogsDirectory => Path.Combine(DataRoot, "Logs");

    /// <summary>缓存目录（Stage 2 仅建立目录，功能后续实现）。</summary>
    public string CacheDirectory => Path.Combine(DataRoot, "Cache");

    /// <summary>备份目录（Stage 2 仅建立目录，功能后续实现）。</summary>
    public string BackupDirectory => Path.Combine(DataRoot, "Backup");

    /// <summary>
    /// 「未完成任务进度」快照文件。
    ///
    /// 放在 Database 目录而不是 Cache：它不是可以随便丢的缓存 ——
    /// 丢掉它的直接后果就是「上次扫到哪」永远找不回来了。
    /// 和数据放一起，备份数据目录时它也会被带上。
    /// </summary>
    public string JobCheckpointFile => Path.Combine(DatabaseDirectory, "pending-task.json");

    /// <summary>界面偏好设置文件（例如「关闭提示不再显示」）。</summary>
    public string UiSettingsFile => Path.Combine(DatabaseDirectory, "ui-settings.json");

    /// <summary>
    /// 「Platform 接入」的用户配置（是否接入、管道名等）。
    ///
    /// ⚠️ 和 <see cref="UiSettingsFile"/> 放在一起、也同样是「和数据目录同生共死的小文件」，
    ///    但它是【独立的一份】—— 因为「要不要接入 Platform」不是界面偏好，
    ///    而是这台机器是否参与生态的【显式决定】，语义完全不同，不该混在同一个文件里。
    ///
    /// ⚠️ 文件不存在（或损坏）⇒ 一律当作「不接入」。这是刻意的：
    ///    接入必须先由用户显式打开，程序绝不替用户决定。
    /// </summary>
    public string PlatformSettingsFile => Path.Combine(DatabaseDirectory, "platform-settings.json");

    /// <summary>
    /// 「Platform 任务流水账」文件（生态接入：断线恢复用）。
    ///
    /// ⚠️ 和 <see cref="JobCheckpointFile"/> 一样放在 Database 目录：
    ///    它不是可以随便丢的缓存 —— 丢掉它的直接后果是
    ///    「上次执行到一半就被杀掉的任务」永远无法被识别出来。
    ///
    /// ⚠️ 未接入 Platform 时这个文件【永远不会被创建】。
    /// </summary>
    public string PlatformTaskJournalFile => Path.Combine(DatabaseDirectory, "platform-tasks.json");

    /// <summary>
    /// 「等待用户授权的 Platform 任务」文件（Stage 6-B）。
    ///
    /// ⚠️ 必须落盘，不能只放内存：这些任务在 Platform 上停在 <c>WaitingForUser</c>，
    ///    而 <c>ListPendingTasks</c> **不会**返回它们 —— 一旦程序重启、
    ///    这份清单丢了，这些任务就永远没有任何人能再处理，永远卡在 Platform 上。
    ///
    /// ⚠️ 和 <see cref="PlatformTaskJournalFile"/> 一样，它是**派生数据**：
    ///    删掉它不会丢用户的素材，只会让「待授权列表」清空（Platform 侧的任务仍在）。
    /// </summary>
    public string PlatformAwaitingFile => Path.Combine(DatabaseDirectory, "platform-awaiting.json");

    /// <summary>
    /// 「音频库状态快照」目录。
    ///
    /// 单独一个目录而不是塞进 Database：它是一份**派生数据** ——
    /// 删掉它程序照常运行（只是下次启动少做一次变动检测），
    /// 所以不该和数据库文件混在一起，免得有人以为它和数据同等重要。
    /// </summary>
    public string SnapshotDirectory => Path.Combine(DataRoot, "Snapshot");

    /// <summary>
    /// 「音频库状态快照」文件（启动变动检测用）。
    ///
    /// ⚠️ 它是 JSON 文件，**不是数据库表** —— 加表/加列会动到用户真实数据的结构，
    /// 而这份快照随时可以丢弃重建，没有那个必要。
    /// </summary>
    public string LibraryStateFile => Path.Combine(SnapshotDirectory, "latest.snapshot.json");

    /// <summary>需要存在的全部目录，顺序为从外到内。</summary>
    public IReadOnlyList<string> AllDirectories =>
    [
        DataRoot,
        DatabaseDirectory,
        LogsDirectory,
        CacheDirectory,
        BackupDirectory,
        SnapshotDirectory,
    ];

    /// <summary>
    /// 建立数据目录结构。可以重复调用，目录已存在时不会报错。
    /// </summary>
    public void EnsureDirectoriesCreated()
    {
        foreach (var directory in AllDirectories)
        {
            Directory.CreateDirectory(directory);
        }
    }
}
```
