using System.Text.Json.Nodes;

namespace WEN.Audio.Contracts;

/// <summary>
/// 本机工具类型。Platform 发现的对象统一用这个枚举分类，
/// 但不允许把"发现了一个软件"当成"发现了这个软件的能力"——能力在
/// <see cref="ToolCapability"/> 里单独表达，见 docs/Spec/tool-catalog.md。
/// </summary>
public enum ToolKind
{
    /// <summary>独立安装的软件（注册表 Uninstall 项可查）。</summary>
    Application = 0,

    /// <summary>VST3 插件（.vst3 bundle 或裸 DLL）。</summary>
    Vst3Plugin = 1,

    /// <summary>VST2 插件（.dll，兼容性受限，见 tool-catalog.md）。</summary>
    Vst2Plugin = 2,

    /// <summary>音源 / 采样库（Kontakt、Kangaroo 等宿主可见的内容库）。</summary>
    SampleLibrary = 3,

    /// <summary>插件预设（.vstpreset / .fxp / .fxb 集合）。</summary>
    Preset = 4,

    /// <summary>本地 AI 模型文件（gguf / safetensors / ollama manifest）。</summary>
    LocalModel = 5,

    /// <summary>命令行工具（PATH 内可执行文件）。</summary>
    CliTool = 6,

    /// <summary>SDK / API（.NET 程序集、头文件、Python 包等）。</summary>
    Sdk = 7,

    /// <summary>自动化脚本（.ps1 / .py / .bat 等）。</summary>
    AutomationScript = 8,

    /// <summary>无法归类但确实存在的对象。</summary>
    Unknown = 99,
}

/// <summary>
/// 工具条目状态。与 <see cref="VerificationLevel"/> 正交：
/// 状态说"东西还在不在"，验证等级说"我们确认到什么程度"。
/// </summary>
public enum ToolState
{
    /// <summary>在最近一次扫描中确认存在。</summary>
    Active = 0,

    /// <summary>上次见过，本次扫描所有已知位置都不存在（可能是卸载/移动/盘未插）。</summary>
    Missing = 1,

    /// <summary>位置变了，但身份（CID / 名称+厂商）匹配，已更新路径。</summary>
    Moved = 2,

    /// <summary>所在卷离线，不能判为卸载。</summary>
    OfflineVolume = 3,

    /// <summary>需要人工确认（同名多份、证据冲突）。</summary>
    NeedsReview = 4,
}

/// <summary>
/// 验证等级。整数有序：只有真正做过对应动作才能升到该等级。
/// 禁止把"文件存在"写成"可完整控制"。
/// </summary>
public enum VerificationLevel
{
    /// <summary>已发现：文件或注册表项存在，除此之外一无所知。</summary>
    Discovered = 0,

    /// <summary>已识别：能读出名称、版本、厂商等可用于说明书的信息。</summary>
    Identified = 1,

    /// <summary>已验证：至少两条独立证据互相印证（如文件元数据 + 注册表项一致）。</summary>
    Verified = 2,

    /// <summary>可自动调用：存在确定的、非 GUI 的调用入口（CLI / API / 协议）。</summary>
    Invocable = 3,

    /// <summary>可完整控制：能以参数化方式驱动并确认结果（本版本尚未对任何真实工具达成）。</summary>
    Controllable = 4,
}

/// <summary>
/// 风险等级。按"做了会怎样"排序，Agent 调用前必须看这一项。
/// </summary>
public enum RiskLevel
{
    /// <summary>只读查询：读文件信息、读参数，不改任何状态。</summary>
    ReadOnly = 0,

    /// <summary>普通操作：启动程序、加载插件、执行无副作用命令。</summary>
    Normal = 1,

    /// <summary>可逆修改：改设置、挪文件，但能还原。</summary>
    Reversible = 2,

    /// <summary>不可逆操作：删除、覆盖、写坏工程文件。</summary>
    Irreversible = 3,

    /// <summary>外部网络操作：联网下载、上传。</summary>
    Network = 4,

    /// <summary>可能产生费用：调用付费 API、购买、订阅。</summary>
    Costly = 5,
}

/// <summary>调用方式：说明书里"怎么用它"的机器可读表达。</summary>
public enum InvocationKind
{
    /// <summary>没有已知的可编程入口（只能人点）。</summary>
    None = 0,

    /// <summary>命令行参数调用。</summary>
    CommandLine = 1,

    /// <summary>进程内 API / 程序集引用。</summary>
    Library = 2,

    /// <summary>本地 IPC（命名管道 / socket / 本地 JSON-RPC）。</summary>
    LocalProtocol = 3,

    /// <summary>HTTP / REST 本地或远端服务。</summary>
    HttpApi = 4,

    /// <summary>插件宿主接口（VST3 / VST2 宿主加载）。</summary>
    PluginHost = 5,

    /// <summary>GUI 自动化（窗口控件 / 模拟输入）。</summary>
    GuiAutomation = 6,

    /// <summary>文件接口（读目录、写文件、约定的交换格式）。</summary>
    FileInterface = 7,
}

/// <summary>工具位置：一个工具可以有多个安装位置（同版本重复安装、多盘副本）。</summary>
public sealed record ToolLocation
{
    /// <summary>绝对路径（文件或目录）。</summary>
    public required string Path { get; init; }

    /// <summary>该位置的形态：bundle / dll / exe / registry / directory / file。</summary>
    public required string Form { get; init; }

    /// <summary>本次扫描时是否真实存在。</summary>
    public bool Exists { get; init; }

    public long? SizeBytes { get; init; }

    /// <summary>发现该位置的证据来源，如 "vst3:standard-dir" / "registry:uninstall-hklm64"。</summary>
    public string? Source { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }
}

/// <summary>能力参数（"这个能力需要什么输入"）。</summary>
public sealed record ToolParameter
{
    public required string Name { get; init; }

    /// <summary>类型：string / int / float / bool / path / enum。</summary>
    public required string Type { get; init; }

    public bool Required { get; init; }

    public string? Description { get; init; }
}

/// <summary>
/// 一项能力。一个工具可以有多项能力，每项能力独立标注调用方式、验证等级和风险。
/// 这是"说明书"的核心单元：Agent 只依赖这里，不靠猜。
/// </summary>
public sealed record ToolCapability
{
    /// <summary>能力稳定标识，如 "scan" / "render" / "read-parameters"。</summary>
    public required string CapabilityId { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>能力类别：query / operation / automation。</summary>
    public required string Category { get; init; }

    public IReadOnlyList<ToolParameter> Inputs { get; init; } = [];

    /// <summary>输出类型描述，如 "audio/wav" / "json" / "selection"。</summary>
    public IReadOnlyList<string> Outputs { get; init; } = [];

    public InvocationKind Invocation { get; init; } = InvocationKind.None;

    /// <summary>具体调用串或入口（可为空：只描述"有入口"而不给具体命令）。</summary>
    public string? InvocationHint { get; init; }

    /// <summary>该能力当前验证到的等级。</summary>
    public VerificationLevel Level { get; init; } = VerificationLevel.Discovered;

    public RiskLevel Risk { get; init; } = RiskLevel.ReadOnly;

    /// <summary>已知限制：为什么现在还不能用、或者用起来有什么坑。</summary>
    public string? Limitation { get; init; }
}

/// <summary>
/// 统一能力说明书条目。既可给人读（Name/Description/Limitations），
/// 也可给 Agent 直接消费（Capabilities/Invocation/Risk/Level）。
/// </summary>
public sealed record ToolRecord
{
    /// <summary>
    /// 稳定身份。优先用与路径无关的证据（VST3 的 CID、注册表产品码），
    /// 其次才用规范化路径。移动/改名不换 ID，见 ADR-015。
    /// </summary>
    public required string ToolId { get; init; }

    public required string Name { get; init; }

    public required ToolKind Kind { get; init; }

    public string? Version { get; init; }

    public string? Vendor { get; init; }

    /// <summary>安装根目录（软件）或插件所在目录。</summary>
    public string? InstallPath { get; init; }

    /// <summary>可执行文件路径（软件 / CLI）或插件二进制路径。</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>一句话功能描述（面向普通用户）。</summary>
    public string? Description { get; init; }

    public IReadOnlyList<ToolLocation> Locations { get; init; } = [];

    public IReadOnlyList<ToolCapability> Capabilities { get; init; } = [];

    /// <summary>依赖项（运行时、宿主、驱动等）。</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>兼容性标注，如 "platform:windows-x64" / "format:vst3-3.7"。仅写有证据的项。</summary>
    public IReadOnlyList<string> Compatibility { get; init; } = [];

    public ToolState State { get; init; } = ToolState.Active;

    /// <summary>整体验证等级 = 已确认能力中的最高等级。</summary>
    public VerificationLevel Level { get; init; } = VerificationLevel.Discovered;

    /// <summary>整体风险 = 各项能力中的最高风险。</summary>
    public RiskLevel Risk { get; init; } = RiskLevel.ReadOnly;

    /// <summary>已知限制（为什么不能自动控制、缺什么）。</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public DateTimeOffset? FirstSeenAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }

    public DateTimeOffset? LastVerifiedAt { get; init; }

    /// <summary>最近一次验证的说明（做了什么、得到什么结论）。</summary>
    public string? LastVerificationNote { get; init; }

    /// <summary>机器可读证据：从哪发现的、原始元数据。</summary>
    public JsonObject? Evidence { get; init; }

    /// <summary>内容签名（插件二进制 SHA-256，前 16 字节十六进制）。用于识别同款插件的不同副本。</summary>
    public string? ContentSignature { get; init; }
}

/// <summary>发现请求。</summary>
public sealed record DiscoveryRequest
{
    /// <summary>只扫这些类型；为空表示扫全部。</summary>
    public IReadOnlyList<ToolKind> Kinds { get; init; } = [];

    /// <summary>是否做深度扫描（含预设/音源库/模型目录遍历，耗时更长）。</summary>
    public bool Deep { get; init; }

    /// <summary>
    /// 是否允许执行探测命令（如 `tool --version`）。
    /// 默认 false：Platform 不擅自运行本机程序。
    /// </summary>
    public bool AllowProcessProbe { get; init; }

    /// <summary>额外的扫描根目录（用于测试夹具与非常规安装位置）。</summary>
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];

    /// <summary>
    /// 只扫 ExtraRoots，忽略本机标准安装位置与注册表。
    /// 用途：用户把音源库/插件放在自定义盘符时做定向扫描，
    /// 以及验收测试要求"不依赖本机已装了什么"的可复现场景。
    /// </summary>
    public bool RootsOnly { get; init; }
}

/// <summary>发现结果汇总（一次扫描的账）。</summary>
public sealed record DiscoverySummary
{
    public required string RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public int TotalFound { get; init; }

    public int Added { get; init; }

    public int Updated { get; init; }

    public int Unchanged { get; init; }

    /// <summary>本次扫描确认已消失的条目数（状态置 Missing，不物理删除）。</summary>
    public int Missing { get; init; }

    /// <summary>按类型统计。</summary>
    public IReadOnlyDictionary<string, int> ByKind { get; init; } = new Dictionary<string, int>();

    /// <summary>扫描过程中的非致命错误（某个目录无权限等），必须如实返回。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public long ElapsedMilliseconds { get; init; }
}

/// <summary>工具查询条件（ListTools）。</summary>
public sealed record ToolQuery
{
    public IReadOnlyList<ToolKind> Kinds { get; init; } = [];

    public IReadOnlyList<ToolState> States { get; init; } = [];

    /// <summary>最低验证等级（含）。</summary>
    public VerificationLevel? MinLevel { get; init; }

    /// <summary>只返回风险不高于该等级的条目。</summary>
    public RiskLevel? MaxRisk { get; init; }

    /// <summary>名称/厂商/路径模糊匹配（不区分大小写）。</summary>
    public string? Text { get; init; }

    public int Limit { get; init; } = 200;

    public int Offset { get; init; }
}

/// <summary>单个工具的验证结果。</summary>
public sealed record ToolVerificationResult
{
    public required string ToolId { get; init; }

    public required string Name { get; init; }

    public VerificationLevel PreviousLevel { get; init; }

    public VerificationLevel Level { get; init; }

    public ToolState State { get; init; }

    /// <summary>本次验证做了什么、得到什么结论。</summary>
    public required string Note { get; init; }

    /// <summary>等级或状态是否发生变化。</summary>
    public bool Changed { get; init; }
}

/// <summary>
/// 能力说明书整体导出（GetToolCatalog）。这是给 Library / Sound Designer
/// 一次性拉走用的文档，带 schema 版本，可以被缓存。
/// </summary>
public sealed record ToolCatalogDocument
{
    public required string SchemaVersion { get; init; }

    public required DateTimeOffset GeneratedAt { get; init; }

    public required string HostVersion { get; init; }

    public required string ProtocolVersion { get; init; }

    public required string MachineName { get; init; }

    /// <summary>本次导出包含的工具数。</summary>
    public required int ToolCount { get; init; }

    public IReadOnlyList<ToolRecord> Tools { get; init; } = [];

    /// <summary>导出时的能力统计（按类型 / 按验证等级）。</summary>
    public IReadOnlyDictionary<string, int> Statistics { get; init; } = new Dictionary<string, int>();

    /// <summary>本次导出已知的缺口说明（不掩盖未验证项）。</summary>
    public IReadOnlyList<string> Caveats { get; init; } = [];
}
