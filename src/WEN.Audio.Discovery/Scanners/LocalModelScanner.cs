using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;

namespace WEN.Audio.Discovery;

/// <summary>
/// 本地 AI 模型扫描器。
///
/// 覆盖三种本机常见形态：
/// 1. Ollama —— `~/.ollama/models/manifests/**` 是模型清单，清单里的 layer digest
///    能对到 `blobs/sha256-*`，因此可以算出真实磁盘占用（不是猜的）；
/// 2. LM Studio / 其它 GGUF —— 直接找 `.gguf` 文件；
/// 3. HuggingFace 缓存 —— `models--org--name` 目录。
///
/// 边界：只登记"模型文件在不在、多大"，不验证模型能否被加载或推理。
/// 那需要对应运行时（ollama serve / llama.cpp），本平台不代跑。
/// </summary>
public sealed class LocalModelScanner : IToolScanner, IIncrementalScanner
{
    private const int MaxDepth = 4;

    public IReadOnlyList<ToolKind> Kinds => [ToolKind.LocalModel];

    public string Name => "local-model";

    public IEnumerable<(string Scope, string Signature)> GetScopes(ScanContext context) =>
        context.Options.ModelRoots
            .Concat(context.Options.ExtraRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => ($"model@{root.ToLowerInvariant()}", ScanSignature.ForTree(root, maxDepth: 3)));

    public Task<ScanOutcome> ScanAsync(ScanContext context)
    {
        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var root in context.Options.ModelRoots.Concat(context.Options.ExtraRoots))
        {
            if (!FsScan.DirectoryExists(root))
            {
                continue;
            }

            try
            {
                CollectOllama(root, tools, errors);
                CollectGguf(root, context, tools, errors);
                CollectHuggingFace(root, tools, errors);
            }
            catch (Exception ex)
            {
                errors.Add($"{root}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return Task.FromResult(new ScanOutcome { Tools = tools.Values.ToList(), Errors = errors });
    }

    private static void CollectOllama(string root, Dictionary<string, ToolRecord> tools, List<string> errors)
    {
        var manifests = Path.Combine(root, "manifests");
        if (!FsScan.DirectoryExists(manifests))
        {
            return;
        }

        var blobs = Path.Combine(root, "blobs");

        foreach (var manifest in FsScan.Files(manifests, "*", MaxDepth, 2000, errors))
        {
            var relative = Path.GetRelativePath(manifests, manifest).Replace('\\', '/');
            // registry.ollama.ai/library/llama3/latest → llama3:latest
            var segments = relative.Split('/');
            if (segments.Length < 2)
            {
                continue;
            }

            var tag = segments[^1];
            var model = segments[^2];

            var key = $"{model}:{tag}";
            long totalBytes = 0;
            var layerCount = 0;

            try
            {
                if (JsonNode.Parse(File.ReadAllText(manifest)) is JsonObject json &&
                    json["layers"] is JsonArray layers)
                {
                    foreach (var layer in layers)
                    {
                        var digest = layer?["digest"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(digest))
                        {
                            continue;
                        }

                        layerCount++;
                        var blobPath = Path.Combine(blobs, digest.Replace(':', '-'));
                        totalBytes += FsScan.SizeOf(blobPath) ?? 0;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                errors.Add($"{manifest}: manifest unreadable ({ex.Message})");
            }

            var record = BuildModel(
                key,
                $"{model} ({tag})",
                "ollama",
                manifest,
                totalBytes > 0 ? totalBytes : null,
                new JsonObject
                {
                    ["runtime"] = "ollama",
                    ["manifestPath"] = manifest,
                    ["layerCount"] = layerCount,
                },
                errors);

            tools[record.ToolId] = record;
        }
    }

    private static void CollectGguf(
        string root, ScanContext context, Dictionary<string, ToolRecord> tools, List<string> errors)
    {
        foreach (var file in FsScan.Files(root, "*.gguf", MaxDepth, 500, errors))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var record = BuildModel(
                name.ToLowerInvariant(),
                name,
                "gguf",
                file,
                FsScan.SizeOf(file),
                new JsonObject { ["runtime"] = "gguf", ["path"] = file },
                errors);

            if (tools.TryGetValue(record.ToolId, out var existing))
            {
                tools[record.ToolId] = existing with
                {
                    Locations = existing.Locations.Concat(record.Locations).ToList(),
                };
            }
            else
            {
                tools[record.ToolId] = record;
            }
        }
    }

    private static void CollectHuggingFace(string root, Dictionary<string, ToolRecord> tools, List<string> errors)
    {
        foreach (var directory in FsScan.Directories(root, "models--*", 1, 300, errors))
        {
            var folder = Path.GetFileName(directory);
            // models--org--name
            var parts = folder.Split("--", StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var key = $"hf:{parts[1]}/{parts[2]}";
            var record = BuildModel(
                key,
                $"{parts[2]} ({parts[1]})",
                "huggingface",
                directory,
                null,
                new JsonObject { ["runtime"] = "transformers", ["cachePath"] = directory },
                errors);

            tools[record.ToolId] = record;
        }
    }

    private static ToolRecord BuildModel(
        string key,
        string name,
        string runtime,
        string path,
        long? sizeBytes,
        JsonObject evidence,
        List<string> errors)
    {
        var capabilities = new List<ToolCapability>
        {
            new()
            {
                CapabilityId = "presence",
                Name = "存在性",
                Description = "模型文件/清单位于本机。",
                Category = "query",
                Outputs = ["path"],
                Invocation = InvocationKind.FileInterface,
                Level = VerificationLevel.Identified,
                Risk = RiskLevel.ReadOnly,
            },
            new()
            {
                CapabilityId = "inference",
                Name = "推理",
                Description = $"通过 {runtime} 运行时加载并推理。",
                Category = "operation",
                Inputs = [new ToolParameter { Name = "prompt", Type = "string", Required = true }],
                Outputs = ["text"],
                Invocation = runtime == "ollama" ? InvocationKind.LocalProtocol : InvocationKind.None,
                Level = VerificationLevel.Discovered,
                Risk = RiskLevel.Normal,
                Limitation = $"未验证：需要 {runtime} 运行时处于运行状态，本平台不代跑推理。",
            },
        };

        return new ToolRecord
        {
            ToolId = ToolIdentity.ForModel(key),
            Name = name,
            Kind = ToolKind.LocalModel,
            Version = null,
            Vendor = runtime,
            InstallPath = Directory.Exists(path) ? path : Path.GetDirectoryName(path),
            ExecutablePath = null,
            Locations =
            [
                new ToolLocation
                {
                    Path = path,
                    Form = Directory.Exists(path) ? "directory" : "file",
                    Exists = true,
                    SizeBytes = sizeBytes,
                    Source = "model-root",
                    LastSeenAt = DateTimeOffset.UtcNow,
                },
            ],
            Capabilities = capabilities,
            Compatibility = ["platform:windows"],
            State = ToolState.Active,
            Level = VerificationLevel.Identified,
            Risk = RiskLevel.Normal,
            Limitations = ["只登记文件与大小，未验证加载与推理。"],
            Tags = ["ai-model", runtime],
            FirstSeenAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            LastVerificationNote = "模型文件/清单可读。",
            Evidence = evidence,
        };
    }
}
