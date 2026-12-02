using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 工具身份生成（ADR-015）。
///
/// 核心规则：**身份优先来自与路径无关的证据**。
/// - VST3：用模块 CID（Class ID，插件自己声明的稳定标识），换目录不换身份；
/// - 软件：用"规格化产品名 + 厂商"，升级换版本号不换身份；
/// - 其它：退到规范化路径。
/// 这样重装到别的盘不会在说明书里变成两个不同工具。
/// </summary>
public static partial class ToolIdentity
{
    private const int IdHashLength = 20;

    public static string PrefixOf(ToolKind kind) => kind switch
    {
        ToolKind.Application => "app",
        ToolKind.Vst3Plugin => "vst3",
        ToolKind.Vst2Plugin => "vst2",
        ToolKind.SampleLibrary => "lib",
        ToolKind.Preset => "preset",
        ToolKind.LocalModel => "model",
        ToolKind.CliTool => "cli",
        ToolKind.Sdk => "sdk",
        ToolKind.AutomationScript => "script",
        _ => "unk",
    };

    /// <summary>VST3：有 CID 就用 CID（跨机器稳定），否则用 厂商+名称，最后退路径。</summary>
    public static string ForVst3(string? cid, string? vendor, string? name, string path)
    {
        if (!string.IsNullOrWhiteSpace(cid))
        {
            return Build(ToolKind.Vst3Plugin, "cid:" + NormalizeCid(cid));
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            return Build(ToolKind.Vst3Plugin, "name:" + Fold(vendor) + "|" + Fold(name));
        }

        return Build(ToolKind.Vst3Plugin, "path:" + NormalizePath(path));
    }

    /// <summary>VST2：没有稳定类 ID，用 厂商+名称；读不出就用路径。</summary>
    public static string ForVst2(string? vendor, string? name, string path) =>
        string.IsNullOrWhiteSpace(name)
            ? Build(ToolKind.Vst2Plugin, "path:" + NormalizePath(path))
            : Build(ToolKind.Vst2Plugin, "name:" + Fold(vendor) + "|" + Fold(name));

    /// <summary>已安装软件：规格化产品名 + 厂商（ProductCode 优先，MSI 产品码最稳）。</summary>
    public static string ForApplication(string displayName, string? publisher, string? productCode)
    {
        if (!string.IsNullOrWhiteSpace(productCode))
        {
            return Build(ToolKind.Application, "msi:" + Fold(productCode));
        }

        return Build(ToolKind.Application,
            "name:" + Fold(NormalizeProductName(displayName)) + "|" + Fold(publisher));
    }

    public static string ForCli(string executableName) =>
        Build(ToolKind.CliTool, "exe:" + Fold(executableName));

    public static string ForModel(string modelKey) => Build(ToolKind.LocalModel, "key:" + Fold(modelKey));

    public static string ForLibrary(string libraryKey) => Build(ToolKind.SampleLibrary, "key:" + Fold(libraryKey));

    public static string ForPresetSet(string vendorProductKey) => Build(ToolKind.Preset, "set:" + Fold(vendorProductKey));

    public static string ForSdk(string sdkKey) => Build(ToolKind.Sdk, "key:" + Fold(sdkKey));

    public static string ForScript(string path) => Build(ToolKind.AutomationScript, "path:" + NormalizePath(path));

    public static string ForPath(ToolKind kind, string path) => Build(kind, "path:" + NormalizePath(path));

    private static string Build(ToolKind kind, string identity)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return PrefixOf(kind) + "-" + Convert.ToHexString(hash, 0, IdHashLength / 2).ToLowerInvariant();
    }

    /// <summary>
    /// 规格化产品名：去掉版本号、架构后缀、末尾标点。
    /// 这是"升级后仍是同一个工具"的关键——否则每次升级都在说明书里多出一条。
    /// </summary>
    public static string NormalizeProductName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var value = raw.Trim();

        // 括号里的架构/版本标注：(x64)、(64-bit)、(Version 3.5)
        value = ParentheticalNoise().Replace(value, " ");

        // 显式版本标记：v1.2.3 / version 1.2 / Ver 2.0
        value = VersionToken().Replace(value, " ");

        // 末尾裸版本号："Ozone 11"、"Studio One 6.1"
        value = TrailingVersion().Replace(value, " ");

        // 独立架构词
        value = ArchitectureSuffix().Replace(value, " ");

        return Whitespace().Replace(value, " ").Trim(' ', '-', '–', '—', ',', '.');
    }

    /// <summary>路径规范化：统一分隔符、去掉尾部分隔符、忽略大小写。</summary>
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var value = path.Trim().Replace('/', '\\');
        value = value.TrimEnd('\\');
        return value.ToLowerInvariant();
    }

    private static string NormalizeCid(string cid) =>
        cid.Replace("{", string.Empty).Replace("}", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

    private static string Fold(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    [GeneratedRegex(@"\([^)]*(x64|x86|64-bit|32-bit|version|ver\.?)\s*[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ParentheticalNoise();

    [GeneratedRegex(@"\b(v|ver\.?|version)\s*\d+(\.\d+)*\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionToken();

    [GeneratedRegex(@"\s+\d+(\.\d+)*\s*$")]
    private static partial Regex TrailingVersion();

    [GeneratedRegex(@"\b(x64|x86|amd64|win64|win32|64\s*-?\s*bit|32\s*-?\s*bit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArchitectureSuffix();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Whitespace();
}
