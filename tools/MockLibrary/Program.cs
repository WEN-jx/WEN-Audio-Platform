using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Fixtures;
using WEN.Audio.SDK;

namespace MockLibrary;

/// <summary>
/// Mock Library：模拟 WEN Sound Library 的 Platform 接入行为。
/// 流程：连接注册 → 扫描建资产 → 用户确认/重命名 → 创建 Cleaner 整理任务 →
///       自动接收结果 → 一致性验证 → 输出报告。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = GetArg(args, "--host");
        var root = GetArg(args, "--root") ?? throw new ArgumentException("--root required");
        var report = GetArg(args, "--report") ?? "mock-library-report.json";
        var organizedRoot = root + "-organized";

        var checks = new List<object>();
        bool Check(string name, bool ok, string? detail = null)
        {
            checks.Add(new { check = name, ok, detail });
            Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name} {detail}");
            return ok;
        }

        var options = new SdkOptions
        {
            ApplicationId = "wen.sound-library.mock",
            DisplayName = "Mock Library",
            Version = "1.0.0",
            Kind = ApplicationKind.SoundLibrary,
            Capabilities = [Capability.Search, Capability.Preview, Capability.Tag, Capability.Rename, Capability.Publish, Capability.AssetManagement],
            HostExecutablePath = host,
            AutoStartHost = host is not null,
            ConnectTimeoutMs = 4000,
        };

        await using var client = new PlatformClient(options);
        var receivedEvents = new List<EventEnvelope>();
        var taskCompletion = new TaskCompletionSource<EventEnvelope>();

        try
        {
            await client.ConnectAsync();
            Check("connect_and_register", true, client.Platform?.ProtocolVersion);

            await client.SubscribeEventsAsync(envelope =>
            {
                lock (receivedEvents)
                {
                    receivedEvents.Add(envelope);
                }

                if (envelope.EventType == EventType.TaskCompleted)
                {
                    taskCompletion.TrySetResult(envelope);
                }

                return Task.CompletedTask;
            });

            // ---------- 第一步：扫描并建立资产身份 ----------
            var files = Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories).OrderBy(p => p).ToArray();
            Check("fixture_files_found", files.Length >= 8, $"files={files.Length}");

            var pathToAsset = new Dictionary<string, AssetId>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var hash = SyntheticAudio.Sha256OfFile(file);
                var asset = await client.CreateAssetAsync(new AssetDraft
                {
                    Locations = [new AssetLocation { Path = file, IsPrimary = true }],
                    ContentHash = hash,
                    Metadata = new AssetMetadata { FileName = Path.GetFileName(file), Extension = ".wav" },
                    Libraries = [new LibraryRef { LibraryId = "fixture-1", Name = "Fixture Library" }],
                });
                pathToAsset[file] = asset.AssetId;
            }

            Check("assets_created", pathToAsset.Count == files.Length, $"assets={pathToAsset.Count}");

            // 内容相同不同文件 ⇒ 不同 Asset ID，相同 Content ID
            var dupA = pathToAsset.First(kv => kv.Key.EndsWith("a-copy.wav", StringComparison.OrdinalIgnoreCase));
            var dupB = pathToAsset.First(kv => kv.Key.EndsWith("b-copy.wav", StringComparison.OrdinalIgnoreCase));
            var assetA = await client.GetAssetAsync(dupA.Value);
            var assetB = await client.GetAssetAsync(dupB.Value);
            Check("same_content_different_asset_id", assetA.AssetId != assetB.AssetId);
            Check("same_content_same_content_id",
                assetA.Content.ContentId == assetB.Content.ContentId,
                assetA.Content.ContentId);

            // 同名不同内容 ⇒ 不同 Content ID
            var sameName1 = pathToAsset.First(kv => kv.Key.Replace('\\', '/').Contains("same-name-a/"));
            var sameName2 = pathToAsset.First(kv => kv.Key.Replace('\\', '/').Contains("same-name-b/"));
            var sn1 = await client.GetAssetAsync(sameName1.Value);
            var sn2 = await client.GetAssetAsync(sameName2.Value);
            Check("same_name_different_content_id", sn1.Content.ContentId != sn2.Content.ContentId);

            // ---------- 第二步：用户确认 + 受控重命名 ----------
            var doorPath = pathToAsset.First(kv => kv.Key.EndsWith("door-close.wav", StringComparison.OrdinalIgnoreCase)).Key;
            var doorAssetId = pathToAsset[doorPath];
            var doorBefore = await client.GetAssetAsync(doorAssetId);
            var contentIdBefore = doorBefore.Content.ContentId;

            var renamedPath = Path.Combine(Path.GetDirectoryName(doorPath)!, "door-close-confirmed.wav");
            File.Move(doorPath, renamedPath);
            var doorAfterRename = await client.UpdateAssetLocationAsync(doorAssetId, renamedPath, doorPath);
            pathToAsset[renamedPath] = doorAssetId;
            pathToAsset.Remove(doorPath);

            Check("rename_keeps_asset_id", doorAfterRename.AssetId == doorAssetId);
            Check("rename_keeps_content_id", doorAfterRename.Content.ContentId == contentIdBefore);
            Check("rename_new_path_registered", doorAfterRename.PrimaryPath!.EndsWith("door-close-confirmed.wav", StringComparison.OrdinalIgnoreCase));

            var doorTagged = await client.UpdateMetadataAsync(
                doorAssetId,
                metadata: new AssetMetadata { Description = "User confirmed door close" },
                user: new UserMetadata
                {
                    Tags = [new Tag { Name = "confirmed", Source = MetadataSource.User }],
                    DisplayName = "Door Close (Confirmed)",
                    Favorite = true,
                });
            Check("user_metadata_recorded", doorTagged.User.Tags.Any(t => t.Name == "confirmed") && doorTagged.User.Favorite);

            // ---------- 第三步：创建 Cleaner 整理任务 ----------
            var task = await client.CreateTaskAsync(new TaskCreateRequest
            {
                Type = TaskType.OrganizeLibrary,
                TargetApplicationId = "wen.sound-cleaner.mock",
                InputAssets = pathToAsset.Values.ToArray(),
                Parameters = new JsonObject
                {
                    ["targetRoot"] = organizedRoot,
                    ["rule"] = "by-extension",
                    ["confirmedByName"] = "user",
                },
                IdempotencyKey = "mock-library-e2e-organize-1",
            });
            Check("task_created", task.Status == WEN.Audio.Contracts.TaskStatus.Created, task.TaskId);

            // ---------- 第四~六步：等待 Cleaner 执行并返回 ----------
            var completed = await taskCompletion.Task.WaitAsync(TimeSpan.FromSeconds(90));
            Check("task_completed_event_received", true, completed.Sequence.ToString());

            var result = completed.Payload["result"]?.Deserialize<TaskResult>(JsonDefaults.Wire);
            // 夹具含一对同名不同内容文件（same-name-a/b）：整理时目标已存在，
            // Cleaner 的保护性跳过（绝不覆盖）是正确行为，same-name-b 留在原位。
            var expectedMoved = pathToAsset.Count - 1;
            Check("task_result_counts",
                result is not null
                && result.SuccessCount == expectedMoved
                && result.FailureCount == 0
                && result.SkippedCount == 1,
                result is null ? "null" : $"ok={result.SuccessCount} fail={result.FailureCount} skip={result.SkippedCount}");

            var finalTask = await client.GetTaskAsync(task.TaskId);
            Check("task_status_completed", finalTask?.Status == WEN.Audio.Contracts.TaskStatus.Completed, finalTask?.Status.ToString());

            // ---------- 第七步：最终一致性验证 ----------
            var allMoved = true;
            var allIdKept = true;
            var userMetaKept = true;
            foreach (var (path, assetId) in pathToAsset)
            {
                var asset = await client.GetAssetAsync(assetId);
                allIdKept &= asset.AssetId == assetId;
                var underRoot = asset.PrimaryPath is not null
                    && asset.PrimaryPath.StartsWith(Path.GetFullPath(organizedRoot), StringComparison.OrdinalIgnoreCase);
                if (assetId == sameName2.Value)
                {
                    // 保护性跳过的资产必须留在原路径（宪法：绝不覆盖）
                    if (asset.PrimaryPath is null || !string.Equals(asset.PrimaryPath, sameName2.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        allMoved = false;
                    }
                }
                else if (!underRoot)
                {
                    allMoved = false;
                }

                if (assetId == doorAssetId)
                {
                    userMetaKept &= asset.User.Favorite
                        && asset.User.Tags.Any(t => t.Name == "confirmed" && t.Source == MetadataSource.User)
                        && asset.User.DisplayName == "Door Close (Confirmed)";
                }
            }

            Check("asset_ids_unchanged", allIdKept);
            Check("paths_under_organized_root", allMoved);
            Check("user_metadata_preserved", userMetaKept);

            var movedFileExists = Directory.GetFiles(organizedRoot, "*.wav", SearchOption.AllDirectories).Length == expectedMoved
                && File.Exists(sameName2.Key); // 跳过的文件必须仍在原处
            Check("physical_files_exist", movedFileExists, Directory.GetFiles(organizedRoot, "*.wav", SearchOption.AllDirectories).Length.ToString());

            var eventTypes = receivedEvents.Select(e => e.EventType.ToString()).ToArray();
            // 改名（同目录）应发 AssetRenamed，整理（跨目录）应发 AssetMoved：两者都必须出现
            Check("events_not_lost",
                eventTypes.Contains("TaskCompleted")
                && eventTypes.Contains("AssetRenamed")
                && eventTypes.Contains("AssetMoved"),
                string.Join(",", eventTypes.Distinct()));
            Check("events_no_unhandled_duplicates",
                receivedEvents.Select(e => e.Sequence).Distinct().Count() == receivedEvents.Count);

            // 资产检索（第三方面）
            var search = await client.SearchAssetsAsync(new AssetSearchQuery { Text = "door-close", PageSize = 10 });
            Check("search_works", search.TotalCount >= 1, $"total={search.TotalCount}");

            var failures = checks.OfType<dynamic>().Count(c => !c.ok);
            var reportObject = new
            {
                tool = "MockLibrary",
                ok = failures == 0,
                checks,
                taskId = task.TaskId,
                events = receivedEvents.Select(e => new { e.Sequence, type = e.EventType.ToString(), e.AssetId }),
            };
            File.WriteAllText(report, JsonSerializer.Serialize(reportObject, JsonDefaults.Indented));
            Console.WriteLine($"report: {report}");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            checks.Add(new { check = "unhandled_exception", ok = false, detail = ex.ToString() });
            var reportObject = new { tool = "MockLibrary", ok = false, checks };
            File.WriteAllText(report, JsonSerializer.Serialize(reportObject, JsonDefaults.Indented));
            Console.Error.WriteLine($"[MockLibrary] fatal: {ex}");
            return 1;
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
    }
}
