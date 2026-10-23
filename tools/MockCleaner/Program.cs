using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace MockCleaner;

/// <summary>
/// Mock Cleaner：模拟 WEN Sound Cleaner 的 Platform 接入行为。
/// 行为：连接注册 → 拉取待办任务 → 校验 → 执行物理整理（专用测试目录）→
///       逐项登记 Operation → 更新资产位置 → 返回任务结果。
/// 绝不触碰用户真实音效库（宪法 1.5）。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = GetArg(args, "--host");
        var report = GetArg(args, "--report") ?? "mock-cleaner-report.json";
        var timeoutSeconds = int.TryParse(GetArg(args, "--timeout"), out var t) ? t : 60;

        var options = new SdkOptions
        {
            ApplicationId = "wen.sound-cleaner.mock",
            DisplayName = "Mock Cleaner",
            Version = "1.0.0",
            Kind = ApplicationKind.SoundCleaner,
            Capabilities =
            [
                Capability.Scan, Capability.Organize, Capability.Move, Capability.Rename,
                Capability.Restore, Capability.Hash, Capability.AssetManagement,
            ],
            HostExecutablePath = host,
            AutoStartHost = host is not null,
            ConnectTimeoutMs = 4000,
        };

        await using var client = new PlatformClient(options);

        try
        {
            await client.ConnectAsync();
            Console.WriteLine("[MockCleaner] connected and registered.");

            // 轮询待办任务（与 MockLibrary 并发启动，任务可能稍后创建）
            var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
            IReadOnlyList<TaskRecord> pending = [];
            while (DateTimeOffset.UtcNow < deadline)
            {
                pending = await client.ListPendingTasksAsync();
                if (pending.Count > 0)
                {
                    break;
                }

                await Task.Delay(500);
            }

            Console.WriteLine($"[MockCleaner] pending tasks: {pending.Count}");
            if (pending.Count == 0)
            {
                File.WriteAllText(report, JsonSerializer.Serialize(
                    new { tool = "MockCleaner", ok = true, tasksHandled = 0, note = "no pending tasks within timeout" },
                    JsonDefaults.Indented));
                return 0;
            }

            var handled = 0;
            foreach (var task in pending)
            {
                if (task.Type != TaskType.OrganizeLibrary)
                {
                    continue;
                }

                await client.AcceptTaskAsync(task.TaskId);
                await client.UpdateTaskStatusAsync(task.TaskId, WEN.Audio.Contracts.TaskStatus.Running);

                var targetRoot = task.Parameters?["targetRoot"]?.GetValue<string>()
                    ?? throw new InvalidOperationException("task missing targetRoot");
                var rule = task.Parameters?["rule"]?.GetValue<string>() ?? "by-extension";
                Directory.CreateDirectory(targetRoot);

                var changes = new List<TaskAssetChange>();
                var errors = new List<TaskError>();
                var operationIds = new List<string>();
                var success = 0;
                var failed = 0;
                var skipped = 0;

                foreach (var assetId in task.InputAssets)
                {
                    try
                    {
                        var resolved = await client.ResolveAssetAsync(assetId);
                        var currentPath = resolved.PrimaryPath;
                        if (currentPath is null || !File.Exists(currentPath))
                        {
                            skipped++;
                            errors.Add(new TaskError
                            {
                                Code = "FILE_NOT_FOUND",
                                Message = $"Asset '{assetId}' has no existing physical file.",
                                AssetId = assetId.Value,
                            });
                            continue;
                        }

                        var extension = Path.GetExtension(currentPath).ToLowerInvariant();
                        var subFolder = rule switch
                        {
                            "by-extension" => extension.TrimStart('.'),
                            _ => "misc",
                        };
                        var targetDir = Path.Combine(targetRoot, subFolder);
                        Directory.CreateDirectory(targetDir);
                        var targetPath = Path.Combine(targetDir, Path.GetFileName(currentPath)!);

                        if (string.Equals(Path.GetFullPath(targetPath), Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase))
                        {
                            skipped++;
                            continue;
                        }

                        if (File.Exists(targetPath))
                        {
                            // 目标已存在同名文件：跳过保护（绝不覆盖）
                            skipped++;
                            errors.Add(new TaskError
                            {
                                Code = "TARGET_EXISTS",
                                Message = $"Target already exists: {targetPath}",
                                AssetId = assetId.Value,
                            });
                            continue;
                        }

                        // 物理操作：只有 Cleaner 业务职责范围内才执行（宪法 1.5）
                        var operationId = await client.ReportOperationStartedAsync(
                            OperationType.Organize, [assetId], taskId: task.TaskId,
                            batchId: $"mock-organize-{task.TaskId[..8]}");
                        operationIds.Add(operationId);

                        File.Move(currentPath, targetPath);
                        await client.UpdateAssetLocationAsync(assetId, targetPath, currentPath, operationId);
                        await client.CompleteOperationAsync(operationId, OperationStatus.Completed,
                            new JsonObject { ["from"] = currentPath, ["to"] = targetPath });

                        success++;
                        changes.Add(new TaskAssetChange
                        {
                            AssetId = assetId,
                            OldLocation = currentPath,
                            NewLocation = targetPath,
                            State = AssetState.Moved,
                            OperationId = operationId,
                        });
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        errors.Add(new TaskError
                        {
                            Code = "ORGANIZE_FAILED",
                            Message = ex.Message,
                            AssetId = assetId.Value,
                            Detail = ex.ToString(),
                        });
                    }
                }

                var result = new TaskResult
                {
                    SuccessCount = success,
                    FailureCount = failed,
                    SkippedCount = skipped,
                    Changes = changes,
                    OperationIds = operationIds,
                    Errors = errors,
                    Summary = new JsonObject { ["rule"] = rule, ["targetRoot"] = targetRoot },
                };

                if (failed > 0)
                {
                    // 部分完成：仍以 Completed + IsPartial 返回（宪法 7.3 区分）
                    await client.CompleteTaskAsync(task.TaskId, result, idempotencyKey: $"complete-{task.TaskId}");
                }
                else
                {
                    await client.CompleteTaskAsync(task.TaskId, result, idempotencyKey: $"complete-{task.TaskId}");
                }

                handled++;
                Console.WriteLine($"[MockCleaner] task {task.TaskId}: ok={success} fail={failed} skip={skipped}");
            }

            File.WriteAllText(report, JsonSerializer.Serialize(
                new { tool = "MockCleaner", ok = true, tasksHandled = handled }, JsonDefaults.Indented));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(report, JsonSerializer.Serialize(
                new { tool = "MockCleaner", ok = false, error = ex.ToString() }, JsonDefaults.Indented));
            Console.Error.WriteLine($"[MockCleaner] fatal: {ex}");
            return 1;
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
    }
}
