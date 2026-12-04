namespace WEN.Audio.Contracts;

/// <summary>
/// 产品是否真的接进来了。
///
/// 与 <see cref="VerificationLevel"/> 不是一回事：那个说的是"我们对某个工具知道多少"，
/// 这个说的是"这个产品有没有代码、有没有连上"。混用会让"尚未开发"看起来像"探索等级低"。
/// </summary>
public enum ProductIntegrationState
{
    Integrated = 0,
    PendingIntegration = 1,
}

/// <summary>运行时状态：由静态登记 + 当前在线会话合并得出。</summary>
public enum ProductRuntimeStatus
{
    Online = 0,
    Offline = 1,
    PendingIntegration = 2,
}

/// <summary>生态关系类型。数据流与能力流必须分开，否则"谁给谁供数据"和"谁给谁提供能力"会搅在一起。</summary>
public enum EcosystemRelationKind
{
    DataFlow = 0,
    CapabilityFlow = 1,
}

/// <summary>单条能力的机器可读描述。</summary>
public sealed record ProductCapabilitySpec
{
    public required string CapabilityId { get; init; }

    public required string Description { get; init; }

    public IReadOnlyList<string> Inputs { get; init; } = [];

    public IReadOnlyList<string> Outputs { get; init; } = [];

    public required string Invocation { get; init; }

    public IReadOnlyList<string> Preconditions { get; init; } = [];

    public IReadOnlyList<string> RequiredPermissions { get; init; } = [];

    public IReadOnlyList<string> ErrorCodes { get; init; } = [];

    public required string TimeoutAndCancellation { get; init; }

    public required string VersionCompatibility { get; init; }

    /// <summary>该能力是否已真实存在。未实现的一律标 PendingIntegration，不许写成 Integrated。</summary>
    public ProductIntegrationState IntegrationState { get; init; } = ProductIntegrationState.Integrated;
}

/// <summary>
/// 产品登记（16 项结构化信息）。
/// </summary>
/// <remarks>
/// 这里刻意**不复制** <see cref="ApplicationRegistration"/>：注册是"此刻这个进程怎么连上来的"，
/// 登记是"这个产品是谁"。两者合并成一份必然漂移，所以各存各的，运行时状态由快照装配时合并。
/// </remarks>
public sealed record ProductManifest
{
    public required string Name { get; init; }

    /// <summary>稳定产品 ID，与注册时用的 ApplicationId 一致（如 <c>wen.sound-cleaner</c>）。</summary>
    public required string ProductId { get; init; }

    /// <summary>**产品版本**，不是协议版本。协议版本写在 <see cref="Compatibility"/> 里。</summary>
    public required string Version { get; init; }

    public required ApplicationKind Kind { get; init; }

    public required string Positioning { get; init; }

    public IReadOnlyList<string> Responsibilities { get; init; } = [];

    public IReadOnlyList<string> Inputs { get; init; } = [];

    public IReadOnlyList<string> Outputs { get; init; } = [];

    public IReadOnlyList<ProductCapabilitySpec> Capabilities { get; init; } = [];

    public IReadOnlyList<string> CallableInterfaces { get; init; } = [];

    public required string DataStorageLocation { get; init; }

    public IReadOnlyList<string> Dependencies { get; init; } = [];

    public ProductRuntimeStatus RuntimeStatus { get; init; } = ProductRuntimeStatus.Offline;

    public ProductIntegrationState IntegrationState { get; init; } = ProductIntegrationState.Integrated;

    public required string Compatibility { get; init; }

    public IReadOnlyList<string> PermissionRequirements { get; init; } = [];

    public required string ErrorHandling { get; init; }

    public required string VersioningAndUpgrade { get; init; }
}

/// <summary>生态关系。Mandatory=false 表示"可以这样协作"，不是"必须按这个顺序跑"。</summary>
public sealed record EcosystemRelation
{
    public required string From { get; init; }

    public required string To { get; init; }

    public required EcosystemRelationKind Kind { get; init; }

    public bool Mandatory { get; init; }

    public required string Description { get; init; }
}

/// <summary>只读生态快照：自有产品 + 双流关系 + 外部本机工具汇总。</summary>
public sealed record EcosystemSnapshot
{
    public string SchemaVersion { get; init; } = ProtocolVersions.Current;

    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;

    public IReadOnlyList<ProductManifest> Products { get; init; } = [];

    public IReadOnlyList<EcosystemRelation> Relations { get; init; } = [];

    public int ExternalToolCount { get; init; }

    public IReadOnlyDictionary<string, int> ExternalToolsByKind { get; init; } =
        new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>我们不知道的事。保留这一栏，是因为"没写"和"写了没有"在对接时是两种事故。</summary>
    public IReadOnlyList<string> Caveats { get; init; } = [];
}

/// <summary>
/// 生态登记表与快照装配。
/// </summary>
/// <remarks>
/// 登记内容必须与各仓库**实际代码**一致，不能照规划书写。当前对齐到
/// 2026-12-03 的四个仓库（Cleaner 6b19709 / Library 63e9346 / AudioBus 89d18a9 / Platform 自身）。
/// 产品版本取自各仓库当时的真实版本号，**不是协议版本**。
/// </remarks>
public static class EcosystemRegistry
{
    public const string CleanerId = "wen.sound-cleaner";
    public const string LibraryId = "wen.sound-library";
    public const string DesignerId = "wen.sound-designer";
    public const string AudioBusId = "wen.audio-bus";
    public const string PlatformId = "wen.audio-platform";

    public static IReadOnlyList<ProductManifest> BuildProducts(
        IReadOnlyCollection<string>? onlineApplicationIds = null,
        string? platformDataDirectory = null)
    {
        var online = onlineApplicationIds is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(onlineApplicationIds, StringComparer.OrdinalIgnoreCase);

        // 运行状态只看"此刻连没连上"，集成状态是另一个轴（做到哪一步了）。
        // 以前这里先判集成状态，导致一个已经连上来的产品被报成 PendingIntegration——
        // 两个轴混用，读的人就无法区分"没做"和"做了但没开"。
        ProductRuntimeStatus StatusOf(string appId, ProductIntegrationState state)
        {
            if (online.Contains(appId))
            {
                return ProductRuntimeStatus.Online;
            }

            return state == ProductIntegrationState.PendingIntegration
                ? ProductRuntimeStatus.PendingIntegration
                : ProductRuntimeStatus.Offline;
        }

        return
        [
            new ProductManifest
            {
                Name = "WEN Sound Cleaner",
                ProductId = CleanerId,
                Version = "2.0.0",
                Kind = ApplicationKind.SoundCleaner,
                Positioning = "专业声音资产清理与整理工具（独立产品，不隶属 Library）",
                Responsibilities =
                [
                    "扫描本地声音库并识别声音包与文件夹",
                    "声音包重复与精确重复检测",
                    "资产整理、批量重命名与目录规范化",
                    "安全删除（回收站）与恢复",
                    "整理后复核扫描与资产路径维护",
                ],
                Inputs = ["本地音频目录", "Platform 任务（HashAsset / MoveAsset / RenameAsset）"],
                Outputs =
                [
                    "规范化后的声音资产",
                    "Platform 资产与文件身份映射（CreateAsset / BindAssetFile / MoveAssetFile / SetAssetFileState）",
                ],
                Capabilities =
                [
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "HashAsset",
                        Description = "计算音频文件 SHA-256 内容指纹并同步资产状态",
                        Inputs = ["TaskCreateRequest(Type=HashAsset, InputAssets[])"],
                        Outputs = ["TaskResult(SuccessCount, FailureCount, Changes[])"],
                        Invocation = "Platform Task（CreateTask → Cleaner 任务循环）",
                        Preconditions = ["文件位于已登记库中", "Cleaner 已启用 Platform 接入（默认关闭）"],
                        RequiredPermissions = ["Capability.Hash", "Capability.AssetManagement"],
                        ErrorCodes = ["TASK_NOT_FOUND(-32020)", "ASSET_NOT_FOUND(-32010)"],
                        TimeoutAndCancellation = "支持 CancelTask；单机可中断续跑",
                        VersionCompatibility = "Platform Protocol 1.0 – 1.4",
                    },
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "MoveOrRenameAsset",
                        Description = "安全移动或重命名音频文件，AssetId 与 FileId 保持不变",
                        Inputs = ["TaskCreateRequest(Type=MoveAsset|RenameAsset)", "oldPath", "newPath"],
                        Outputs = ["AssetMoved / AssetRenamed 事件", "更新后的 AssetFileRecord"],
                        Invocation = "Platform Task + MoveAssetFile / UpdateAssetLocation",
                        Preconditions = ["破坏性任务默认进入 WaitingForUser，需用户明确授权"],
                        RequiredPermissions = ["Capability.Move", "Capability.Rename", "Capability.Organize"],
                        ErrorCodes = ["DESTRUCTIVE_OPERATION_NOT_CONFIRMED(-32004)"],
                        TimeoutAndCancellation = "支持 CancelTask；操作闸门互斥，防并发冲突",
                        VersionCompatibility = "Platform Protocol 1.2 – 1.4",
                    },
                ],
                CallableInterfaces =
                [
                    "JSON-RPC Task 类型：HashAsset / MoveAsset / RenameAsset",
                    "出站同步：CreateAsset / BindAssetFile / MoveAssetFile / UpdateAssetLocation / SetAssetFileState",
                ],
                DataStorageLocation =
                    "独立 SQLite（默认 E:\\WEN Sound Cleaner Data\\Database\\wensoundcleaner.db；"
                    + "支持环境变量覆盖，无 E 盘时自动选择非系统盘）",
                Dependencies = ["独立运行零强依赖；可选连接 WEN Audio Platform 1.4"],
                RuntimeStatus = StatusOf(CleanerId, ProductIntegrationState.Integrated),
                IntegrationState = ProductIntegrationState.Integrated,
                Compatibility = "Windows x64 / .NET 10 / Platform Protocol 1.4",
                PermissionRequirements =
                [
                    "Capability: Scan, Hash, Move, Rename, Organize, Restore, AssetManagement, Search",
                    "Declaration: platform.capability.read",
                ],
                ErrorHandling = "离线降级运行；出站有界队列防阻塞扫描；破坏性任务强制人工授权",
                VersioningAndUpgrade = "SQLite user_version 增量迁移（当前 v3；FileAssetMap 独立存活，无 CASCADE）",
            },

            new ProductManifest
            {
                Name = "WEN Sound Library",
                ProductId = LibraryId,
                Version = "2.0.0",
                Kind = ApplicationKind.SoundLibrary,
                Positioning = "专业声音资产管理与检索系统（资产管理中心）",
                Responsibilities =
                [
                    "维护声音素材数据库与元数据",
                    "关键词检索、标签分类与语义辅助检索",
                    "素材预览与物理定位",
                    "消费 Platform 资产变更事件保持路径同步",
                    "向 Sound Designer 提供声音资产（规划中）",
                ],
                Inputs =
                [
                    "本地音频库",
                    "Platform 事件流（AssetCreated / AssetMoved / AssetRenamed / AssetVersionCreated）",
                ],
                Outputs =
                [
                    "结构化检索结果",
                    "元数据投影（UpdateMetadata）",
                    "向 Cleaner 发起整理 / 哈希任务",
                ],
                Capabilities =
                [
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "SyncAssetEvents",
                        Description = "消费资产移动、重命名与版本事件，保持本地路径与内容指纹一致",
                        Inputs = ["PlatformEvent(EventEnvelope)"],
                        Outputs = ["本地文件路径 / 哈希更新"],
                        Invocation = "Platform SubscribeEvents（断线重连后自动重订阅）",
                        Preconditions = ["本地已建立 platform_asset_id 映射"],
                        RequiredPermissions = ["Capability.Search", "Capability.AssetManagement", "platform.capability.read"],
                        ErrorCodes = ["TOKEN_INVALID(-32002)", "EVENT_LOOP_DETECTED(-32060)"],
                        TimeoutAndCancellation = "至少一次投递 + 本地幂等表；未识别事件计入计数并告警，不阻塞后续事件",
                        VersionCompatibility = "Platform Protocol 1.4（内置 vendor SDK 1.4）",
                    },
                ],
                CallableInterfaces =
                [
                    "出站发件箱：SearchAssets / CreateAsset / BindAssetFile / UpdateMetadata",
                    "只读查询：GetToolCatalog / ListTools（需 platform.capability.read）",
                ],
                DataStorageLocation = "独立 SQLite（Library 专属数据目录，不与其它产品共享内部表）",
                Dependencies = ["独立运行零强依赖；内置 Platform 1.4 vendor SDK"],
                RuntimeStatus = StatusOf(LibraryId, ProductIntegrationState.Integrated),
                IntegrationState = ProductIntegrationState.Integrated,
                Compatibility = "Windows x64 / .NET 10 / Platform Protocol 1.4",
                PermissionRequirements =
                [
                    "Capability: Scan, Hash, Search, Preview, Tag, AssetManagement, ImportPlace",
                    "Declaration: platform.capability.read",
                ],
                ErrorHandling = "离线优先：网关失败降级为 Unavailable，不阻塞本地浏览与检索",
                VersioningAndUpgrade = "vendor SDK 独立跟随 Platform 1.x 增量升级",
            },

            new ProductManifest
            {
                Name = "WEN Sound Designer",
                ProductId = DesignerId,
                Version = "2.0.0",
                Kind = ApplicationKind.SoundDesigner,
                Positioning = "智能声音设计 Agent（已建库；读路径已接通，创作与任务路径仍在开发）",
                Responsibilities =
                [
                    "理解创作意图并分析场景与声音逻辑",
                    "规划声音设计任务并组合专业 Skills",
                    "检索 Library 素材，按能力说明书调用本机音源 / 插件 / DAW",
                    "完成制作、编辑、混音与试听质检",
                    "保存工程并交付最终音频",
                ],
                Inputs = ["用户创作指令", "Library 声音资产", "Platform 能力说明书（GetToolCatalog / GetEcosystemSnapshot）"],
                Outputs = ["声音设计工程", "最终音频", "可选派生资产（PublishAsset）"],
                Capabilities =
                [
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "ExecuteSoundDesignWorkflow",
                        Description = "检索素材、调用本机插件与 DAW、试听质检并导出成品",
                        Inputs = ["创作任务规划", "ToolCatalogDocument", "Library 资产列表"],
                        Outputs = ["混音工程与成品音频"],
                        Invocation = "直接调用 Library 与本机工具（不经 Platform 转发业务调用）",
                        Preconditions = ["该产品尚未建立代码库，能力全部处于规划态"],
                        RequiredPermissions = ["platform.capability.read", "Capability.Publish"],
                        ErrorCodes = ["DESTRUCTIVE_OPERATION_NOT_CONFIRMED(-32004)"],
                        TimeoutAndCancellation = "规划：支持任务取消与不可逆操作确认",
                        VersionCompatibility = "目标兼容 Platform Protocol 1.4+",
                        IntegrationState = ProductIntegrationState.PendingIntegration,
                    },
                ],
                CallableInterfaces =
                [
                    "JSON-RPC 只读：Ping / RegisterApplication / CheckCompatibility / "
                    + "GetApplicationCapabilities / GetEcosystemSnapshot / GetToolCatalog / SearchAssets",
                ],
                DataStorageLocation = "待定（开发时确定；不直接修改 Cleaner / Library 内部库）",
                Dependencies = ["独立启动；可选读取 Platform 说明书与 Library 资产"],
                RuntimeStatus = StatusOf(DesignerId, ProductIntegrationState.Integrated),
                IntegrationState = ProductIntegrationState.Integrated,
                Compatibility = "Windows x64 / Platform Protocol 1.4（读路径已验证；创作路径规划中）",
                PermissionRequirements = ["Declaration: platform.capability.read"],
                ErrorHandling = "Platform 不可用时降级为纯本地模式；不可逆操作强制确认",
                VersioningAndUpgrade = "已接通：握手、生态快照、能力说明书、素材拉取（只读）。" +
                                      "未接通：任务协作、资产写入、时间线回传",
            },

            new ProductManifest
            {
                Name = "WEN Audio Bus",
                ProductId = AudioBusId,
                Version = "4.0.0",
                Kind = ApplicationKind.AudioBus,
                Positioning = "Windows 音频路由宿主与隔离子进程插件验证执行器",
                Responsibilities =
                [
                    "系统音频会话 / 设备 / 混音与插件链实时处理",
                    "在隔离子进程中试加载 VST3，防止插件崩溃带走宿主",
                    "向 Platform 上报真实插件加载与崩溃探测结果",
                ],
                Inputs = ["Windows WASAPI 音频会话", "本机 VST3 插件"],
                Outputs = ["实时混音输出", "Platform 插件探测报告（PluginProbeReport）"],
                Capabilities =
                [
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "ReportPluginProbe",
                        Description = "隔离试加载插件后向 Platform 上报可用性或崩溃记录",
                        Inputs = ["PluginProbePayload(cid, name, load, audioProcessed, notes)"],
                        Outputs = ["PluginProbeApplyResult（提升 host-load 等级或写入 doesNotSupport）"],
                        Invocation = "JSON-RPC ReportPluginProbe（fire-and-forget，不阻塞音频与 UI 线程）",
                        Preconditions = ["注册 Kind=AudioBus 且声明 platform.capability.verify"],
                        RequiredPermissions = ["platform.capability.verify"],
                        ErrorCodes = ["CAPABILITY_DENIED(-32003)", "PLUGIN_PROBE_REJECTED(-32085)"],
                        TimeoutAndCancellation = "3 秒有界超时；离线静默降级，不重试",
                        VersionCompatibility = "Platform Protocol 1.4",
                    },
                ],
                CallableInterfaces =
                [
                    "JSON-RPC：Ping / RegisterApplication / GetPlatformInfo / CheckCompatibility / "
                    + "GetApplicationCapabilities / ReportPluginProbe",
                ],
                DataStorageLocation = "独立本地设置与插件索引（不引用任何 Platform 程序集）",
                Dependencies = ["独立运行零强依赖；可选连接 Platform 1.4 管道"],
                RuntimeStatus = StatusOf(AudioBusId, ProductIntegrationState.Integrated),
                IntegrationState = ProductIntegrationState.Integrated,
                Compatibility = "Windows x64 / .NET 10 / Platform Protocol 1.4",
                PermissionRequirements = ["Declaration: platform.capability.verify"],
                ErrorHandling = "异常不泄漏到音频 / UI 线程；Platform 离线时置 Unavailable，本地混音不受影响",
                VersioningAndUpgrade = "镜像线格式协议，由 Stage6Checks 逐字比对 Platform 源码防漂移",
            },

            new ProductManifest
            {
                Name = "WEN Audio Platform",
                ProductId = PlatformId,
                Version = ProtocolVersions.Host,
                Kind = ApplicationKind.Platform,
                Positioning = "WEN 音频生态的产品登记与本机能力基础设施（默认只读说明书）",
                Responsibilities =
                [
                    "发现并登记本机软件、VST3 / VST2、音源库、预设、CLI、模型与 SDK",
                    "维护机器可读的能力地图与产品登记清单",
                    "管理跨产品资产身份、文件身份、事件溯源与任务状态机",
                    "提供令牌、能力授权与本机命名管道 IPC",
                ],
                Inputs = ["本机注册表与标准安装目录", "各产品与第三方客户端的 JSON-RPC 请求"],
                Outputs =
                [
                    "ToolCatalogDocument（外部工具说明书）",
                    "EcosystemSnapshot（自有产品与双流关系）",
                    "PlatformEvent 事件流",
                ],
                Capabilities =
                [
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "DiscoverAndVerifyTools",
                        Description = "增量扫描本机外部工具、插件、音源库并分级验证",
                        Inputs = ["DiscoveryRequest(kinds, deep, allowProcessProbe, incremental)"],
                        Outputs = ["DiscoverySummary", "ToolCatalogDocument"],
                        Invocation = "JSON-RPC DiscoverTools / VerifyTools / GetToolCatalog，或 CatalogInspector CLI",
                        Preconditions = ["Host 进程内严禁加载 VST 插件（仅接受 Audio Bus 上报探测结果）"],
                        RequiredPermissions =
                        [
                            "platform.capability.discover",
                            "platform.capability.read",
                            "platform.capability.verify",
                        ],
                        ErrorCodes = ["CAPABILITY_DENIED(-32003)", "DISCOVERY_FAILED(-32081)", "TOOL_NOT_FOUND(-32080)"],
                        TimeoutAndCancellation = "支持 CancellationToken；CLI 探测 3 秒超时并杀进程树",
                        VersionCompatibility = "Platform Protocol 1.3 – 1.4",
                    },
                    new ProductCapabilitySpec
                    {
                        CapabilityId = "ReadEcosystemManifest",
                        Description = "只读查询自有产品清单、运行状态、能力规范与双流关系",
                        Inputs = ["GetEcosystemSnapshot / ListProducts / GetProductManifest(productId)"],
                        Outputs = ["EcosystemSnapshot / ProductManifest"],
                        Invocation = "JSON-RPC，或 CatalogInspector ecosystem",
                        Preconditions = ["只需已注册会话；不额外要求能力声明"],
                        RequiredPermissions = ["Registered Session Token"],
                        ErrorCodes = ["TOKEN_INVALID(-32002)", "PRODUCT_NOT_FOUND(-32086)"],
                        TimeoutAndCancellation = "纯只读，毫秒级返回",
                        VersionCompatibility = "Platform Protocol 1.4",
                    },
                ],
                CallableInterfaces = ["命名管道 WEN.Audio.Platform.v1 / JSON-RPC 2.0（47 个 Host 方法 + 1 个事件通知）"],
                DataStorageLocation = string.IsNullOrWhiteSpace(platformDataDirectory)
                    ? "Platform 独立 SQLite WAL（21 张表，Schema v5，迁移前强制备份）"
                    : platformDataDirectory,
                Dependencies = ["无外部运行依赖；单实例 Host，空闲 5 分钟自退"],
                RuntimeStatus = ProductRuntimeStatus.Online,
                IntegrationState = ProductIntegrationState.Integrated,
                Compatibility =
                    $"Windows x64 / .NET 10 / Protocol {ProtocolVersions.Current}（MinClient {ProtocolVersions.MinClient}）",
                PermissionRequirements = ["当前用户 SID 的管道 DACL + 进程级随机令牌 + 方法级能力授权"],
                ErrorHandling = "结构化 JSON-RPC 错误码（-32001..-32099）；SQLite 单写入者，迁移失败自动回滚",
                VersioningAndUpgrade = "1.x 向后兼容增量协议；Schema 迁移前强制备份与 integrity_check",
            },
        ];
    }

    public static IReadOnlyList<EcosystemRelation> BuildRelations() =>
    [
        new EcosystemRelation
        {
            From = CleanerId,
            To = LibraryId,
            Kind = EcosystemRelationKind.DataFlow,
            Mandatory = false,
            Description =
                "Cleaner 整理、查重、重命名或移动资产后，经 Platform 的资产/文件身份事件同步给 Library；"
                + "已规范化的声音库可直接进入 Library。非强制顺序。",
        },
        new EcosystemRelation
        {
            From = LibraryId,
            To = DesignerId,
            Kind = EcosystemRelationKind.DataFlow,
            Mandatory = false,
            Description = "Library 向 Designer 提供素材检索、元数据与物理定位（Designer 尚未建库）。",
        },
        new EcosystemRelation
        {
            From = DesignerId,
            To = "final-audio-deliverable",
            Kind = EcosystemRelationKind.DataFlow,
            Mandatory = false,
            Description = "Designer 组合素材、插件与 DAW 完成制作与质检，交付最终声音作品（规划态）。",
        },
        new EcosystemRelation
        {
            From = PlatformId,
            To = CleanerId,
            Kind = EcosystemRelationKind.CapabilityFlow,
            Mandatory = false,
            Description = "Platform 向 Cleaner 提供能力说明书查询、公共文件身份与任务协作协议。",
        },
        new EcosystemRelation
        {
            From = PlatformId,
            To = LibraryId,
            Kind = EcosystemRelationKind.CapabilityFlow,
            Mandatory = false,
            Description = "Platform 向 Library 提供本机能力说明书与资产变更事件流。",
        },
        new EcosystemRelation
        {
            From = PlatformId,
            To = DesignerId,
            Kind = EcosystemRelationKind.CapabilityFlow,
            Mandatory = false,
            Description =
                "Platform 向 Designer 提供本机工具 / 插件 / 音源说明书；"
                + "Designer 读取后直接调用 Library 或本机工具，不经 Platform 中转业务调用。",
        },
        new EcosystemRelation
        {
            From = PlatformId,
            To = AudioBusId,
            Kind = EcosystemRelationKind.CapabilityFlow,
            Mandatory = false,
            Description = "Platform 接收 Audio Bus 上报的插件探测结果，反哺本机能力说明书。",
        },
    ];

    public static EcosystemSnapshot BuildSnapshot(
        IReadOnlyCollection<string>? onlineApplicationIds,
        IReadOnlyList<ToolRecord> externalTools,
        string? platformDataDirectory = null)
    {
        var byKind = externalTools
            .GroupBy(t => t.Kind.ToString(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return new EcosystemSnapshot
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Products = BuildProducts(onlineApplicationIds, platformDataDirectory),
            Relations = BuildRelations(),
            ExternalToolCount = externalTools.Count,
            ExternalToolsByKind = byKind,
            Caveats =
            [
                "WEN Sound Designer 已建库并接通只读路径；其创作工作流（ExecuteSoundDesignWorkflow）仍为规划，未实现。",
                "Platform 只提供说明书与事件，不中转各产品之间的高频业务调用。",
                "外部工具数量来自最近一次扫描结果；未扫描时为 0，不代表机器上没有。",
            ],
        };
    }
}
