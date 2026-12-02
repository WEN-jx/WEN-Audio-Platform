using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 扫描范围配置。默认值来自本机标准安装位置；测试通过覆写这些根目录
/// 指向夹具目录，从而在不碰真实系统的前提下验证扫描逻辑。
/// </summary>
public sealed class DiscoveryOptions
{
    /// <summary>是否读注册表（关掉用于纯目录夹具测试）。</summary>
    public bool ScanRegistry { get; init; } = true;

    /// <summary>是否扫 PATH（命令行工具）。</summary>
    public bool ScanPath { get; init; } = true;

    /// <summary>
    /// 是否探查本机标准安装位置（Program Files / 用户目录 / 注册表）。
    /// 定向扫描（只扫 ExtraRoots）时置 false，扫描器据此安静跳过而不是报错。
    /// </summary>
    public bool StandardRootsEnabled { get; init; } = true;

    /// <summary>VST3 搜索根目录。</summary>
    public IReadOnlyList<string> Vst3Roots { get; init; } = DefaultVst3Roots();

    /// <summary>VST2 搜索根目录。</summary>
    public IReadOnlyList<string> Vst2Roots { get; init; } = DefaultVst2Roots();

    /// <summary>AI 模型目录。</summary>
    public IReadOnlyList<string> ModelRoots { get; init; } = DefaultModelRoots();

    /// <summary>插件预设目录。</summary>
    public IReadOnlyList<string> PresetRoots { get; init; } = DefaultPresetRoots();

    /// <summary>音源/采样库可能所在的根目录（只探查轻量标记文件，不做全盘遍历）。</summary>
    public IReadOnlyList<string> LibraryRoots { get; init; } = DefaultLibraryRoots();

    /// <summary>额外扫描根（用户指定 / 测试夹具）。</summary>
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];

    /// <summary>单个目录最多登记多少个文件（防止 PATH 里堆几千个 exe 把库撑爆）。</summary>
    public int MaxEntriesPerDirectory { get; init; } = 250;

    /// <summary>是否计算插件内容签名（要读整个二进制，慢）。</summary>
    public bool ComputeSignatures { get; init; }

    public static string ProgramFiles =>
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    public static string ProgramFilesX86 =>
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    public static string CommonProgramFiles =>
        Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);

    public static string UserProfile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string LocalAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string AppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static IReadOnlyList<string> DefaultVst3Roots()
    {
        var roots = new List<string>
        {
            Path.Combine(CommonProgramFiles, "VST3"),
            Path.Combine(ProgramFiles, "Common Files", "VST3"),
        };

        if (!string.IsNullOrEmpty(ProgramFilesX86))
        {
            roots.Add(Path.Combine(ProgramFilesX86, "Common Files", "VST3"));
        }

        roots.Add(Path.Combine(LocalAppData, "Programs", "Common", "VST3"));
        return Distinct(roots);
    }

    public static IReadOnlyList<string> DefaultVst2Roots()
    {
        var roots = new List<string>
        {
            Path.Combine(ProgramFiles, "VstPlugins"),
            Path.Combine(ProgramFiles, "VSTPlugins"),
            Path.Combine(ProgramFiles, "Steinberg", "VstPlugins"),
            Path.Combine(ProgramFiles, "Steinberg", "VSTPlugins"),
        };

        if (!string.IsNullOrEmpty(ProgramFilesX86))
        {
            roots.Add(Path.Combine(ProgramFilesX86, "VstPlugins"));
            roots.Add(Path.Combine(ProgramFilesX86, "Steinberg", "VstPlugins"));
        }

        return Distinct(roots);
    }

    public static IReadOnlyList<string> DefaultModelRoots() => Distinct(
    [
        Path.Combine(UserProfile, ".ollama", "models"),
        Path.Combine(UserProfile, ".lmstudio", "models"),
        Path.Combine(UserProfile, ".cache", "huggingface", "hub"),
        Path.Combine(LocalAppData, "LM-Studio", "models"),
        Path.Combine(LocalAppData, "Programs", "Ollama", "models"),
    ]);

    public static IReadOnlyList<string> DefaultPresetRoots() => Distinct(
    [
        Path.Combine(UserProfile, "Documents", "VST3 Presets"),
        Path.Combine(UserProfile, "Documents", "VST Presets"),
        Path.Combine(AppData, "VST3 Presets"),

        // 大量厂商把预设直接放在"文档\<厂商>\<产品>"下（FabFilter 的 .ffp 就是典型）。
        // 只扫这四个扩展名，深度 4，成本可控；不扫文档里的其它文件。
        Path.Combine(UserProfile, "Documents"),
    ]);

    public static IReadOnlyList<string> DefaultLibraryRoots() => Distinct(
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Native Instruments"),
        Path.Combine(UserProfile, "Documents", "Native Instruments"),
    ]);

    private static IReadOnlyList<string> Distinct(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v))
              .Distinct(StringComparer.OrdinalIgnoreCase)
              .ToList();
}

/// <summary>一次扫描的输入上下文。</summary>
public sealed record ScanContext
{
    public required DiscoveryOptions Options { get; init; }

    /// <summary>深度扫描：额外遍历预设/库目录（慢）。</summary>
    public bool Deep { get; init; }

    /// <summary>允许启动被探测程序（默认禁止，见 DiscoveryRequest.AllowProcessProbe）。</summary>
    public bool AllowProcessProbe { get; init; }

    public CancellationToken Cancellation { get; init; }
}

/// <summary>一个扫描器的产出。</summary>
public sealed record ScanOutcome
{
    public IReadOnlyList<ToolRecord> Tools { get; init; } = [];

    /// <summary>非致命问题（目录无权限、文件读不了）。必须向外汇报，不能吞掉。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public static ScanOutcome Empty => new();
}

/// <summary>
/// 扫描器契约。每个扫描器只负责一类对象，且必须做到：
/// 1. 只读，不启动、不修改任何东西（除非显式允许探测）；
/// 2. 发现失败不抛出，把原因放进 Errors；
/// 3. 有能力就填满元数据，没能力就留 null，禁止猜测填充。
/// </summary>
public interface IToolScanner
{
    string Name { get; }

    /// <summary>
    /// 本扫描器覆盖的类型。用途是判定"哪些类型的旧条目该被标为消失"：
    /// 只扫 VST3 的那一轮，绝不能把已装软件全标成 Missing。
    /// </summary>
    IReadOnlyList<ToolKind> Kinds { get; }

    Task<ScanOutcome> ScanAsync(ScanContext context);
}
