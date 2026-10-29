using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace MockAudioBus;

/// <summary>
/// Mock Audio Bus：模拟 WEN Audio Bus 通过 Platform v1.1 通用接口接入。
/// 证明：Audio Bus 不需要 Sound Asset ID；设备/会话/路由/快照使用自己的域对象引用；
/// 可发布领域事件、创建/执行领域任务，并与 1.0 资产应用共用 Host。
/// 这是平台验收用的 Mock，不代表真实 Audio Bus 已接入。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = GetArg(args, "--host");
        var reportPath = GetArg(args, "--report") ?? "mock-audio-bus-report.json";
        var suffix = Guid.CreateVersion7().ToString("N");
        var appId = $"wen.audio-bus.mock.{suffix}";
        var checks = new List<(string Name, bool Ok, string? Detail)>();

        bool Check(string name, bool ok, string? detail = null)
        {
            checks.Add((name, ok, detail));
            Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name} {detail}");
            return ok;
        }

        var options = new SdkOptions
        {
            ApplicationId = appId,
            DisplayName = "Mock Audio Bus",
            Version = "1.1.0",
            Kind = ApplicationKind.AudioBus,
            Capabilities = [],
            CapabilityDeclarations =
            [
                new CapabilityDeclaration { Name = CapabilityNames.PublishEvent },
                new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
                new CapabilityDeclaration { Name = CapabilityNames.TaskExecutor },
                new CapabilityDeclaration { Name = CapabilityNames.AudioDeviceRead },
                new CapabilityDeclaration { Name = CapabilityNames.AudioDeviceControl },
                new CapabilityDeclaration { Name = CapabilityNames.AudioRoutingRead },
                new CapabilityDeclaration { Name = CapabilityNames.AudioRoutingWrite },
                new CapabilityDeclaration { Name = CapabilityNames.AudioSnapshotManage },
            ],
            Domains =
            [
                new DomainDeclaration
                {
                    Domain = PlatformDomains.AudioBus,
                    ObjectTypes =
                    [
                        PlatformObjectTypes.AudioDevice,
                        PlatformObjectTypes.AudioSession,
                        PlatformObjectTypes.AudioRouting,
                        PlatformObjectTypes.AudioSnapshot,
                    ],
                },
            ],
            HostExecutablePath = host,
            AutoStartHost = host is not null,
            ConnectTimeoutMs = 4000,
        };

        await using var client = new PlatformClient(options);
        try
        {
            await client.ConnectAsync();
            Check("connect_and_register", true,
                $"protocol={client.Platform?.ProtocolVersion}, app={appId}");

            Check("no_asset_capability_required", options.Capabilities.Count == 0);
            Check("domain_declared",
                client.Platform is not null
                && client.SupportsFeature(ProtocolFeatures.DomainEvents)
                && client.SupportsFeature(ProtocolFeatures.AudioBus));

            var apps = await client.ListApplicationsAsync();
            var self = apps.FirstOrDefault(a => a.ApplicationId == appId);
            Check("application_discoverable", self is not null);
            Check("discover_domain",
                self?.Domains.Any(d => d.Domain == PlatformDomains.AudioBus) == true,
                self?.Domains.FirstOrDefault(d => d.Domain == PlatformDomains.AudioBus)?.Domain);
            Check("discover_declarations",
                self?.CapabilityDeclarations.Any(d => d.Name == CapabilityNames.PublishEvent) == true);

            // ---------- 领域事件：设备上线，不生成 Sound Asset ----------
            var device = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioDevice,
                Id = $"device-{suffix}",
                ApplicationId = appId,
                DisplayName = "Mock USB Headset",
            };
            var session = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioSession,
                Id = $"session-{suffix}",
                ApplicationId = appId,
                DisplayName = "Mock Session",
            };
            var eventName = "audio-bus.device-added";
            var eventReceived = new TaskCompletionSource<EventEnvelope>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            await client.SubscribeEventsAsync(envelope =>
            {
                if (envelope.EventType == EventType.DomainEvent
                    && envelope.EventName == eventName
                    && envelope.Subject?.Id == device.Id)
                {
                    eventReceived.TrySetResult(envelope);
                }

                return Task.CompletedTask;
            });

            var request = new DomainEventPublishRequest
            {
                Domain = PlatformDomains.AudioBus,
                EventName = eventName,
                Subject = device,
                Objects = [session],
                Payload = new JsonObject
                {
                    ["friendlyName"] = device.DisplayName,
                    ["state"] = "active",
                    ["sampleRate"] = 48000,
                },
                IdempotencyKey = $"device-added-{suffix}",
            };

            var published = await client.PublishDomainEventAsync(request);
            Check("domain_event_published",
                published.EventType == EventType.DomainEvent
                && published.AssetId is null
                && published.Sequence > 0,
                $"sequence={published.Sequence}, eventId={published.EventId}");

            var delivered = await eventReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check("domain_event_delivered",
                delivered.EventId == published.EventId
                && delivered.Subject?.Id == device.Id
                && delivered.Objects?.Count == 1,
                delivered.EventName);

            var duplicate = await client.PublishDomainEventAsync(request);
            Check("domain_event_idempotent",
                duplicate.EventId == published.EventId && duplicate.Sequence == published.Sequence,
                $"sequence={duplicate.Sequence}");

            // ---------- 领域任务：创建/执行快照，不要求 Asset ID ----------
            var routing = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioRouting,
                Id = $"route-{suffix}",
                ApplicationId = appId,
                DisplayName = "Mock Podcast Routing",
            };
            var snapshot = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioSnapshot,
                Id = $"snapshot-{suffix}",
                ApplicationId = appId,
                DisplayName = "Mock Podcast Snapshot",
            };

            var task = await client.CreateDomainTaskAsync(
                targetApplicationId: appId,
                taskName: "audio-bus.capture-snapshot",
                domain: PlatformDomains.AudioBus,
                inputObjects: [routing],
                parameters: new JsonObject { ["name"] = snapshot.DisplayName });
            Check("domain_task_created",
                task.Type == TaskType.DomainTask
                && task.TaskName == "audio-bus.capture-snapshot"
                && task.InputAssets.Count == 0
                && task.InputObjects.Count == 1,
                $"task={task.TaskId}");

            var pending = await client.ListPendingTasksAsync();
            Check("domain_task_pending", pending.Any(t => t.TaskId == task.TaskId));
            var accepted = await client.AcceptTaskAsync(task.TaskId);
            Check("domain_task_accepted", accepted.Status == TaskStatus.Accepted);
            var running = await client.UpdateTaskStatusAsync(task.TaskId, TaskStatus.Running);
            Check("domain_task_running", running.Status == TaskStatus.Running);

            var result = new TaskResult
            {
                SuccessCount = 1,
                FailureCount = 0,
                SkippedCount = 0,
                ObjectChanges =
                [
                    new TaskObjectChange
                    {
                        Object = snapshot,
                        ChangeKind = "created",
                        After = new JsonObject { ["name"] = snapshot.DisplayName },
                    },
                ],
                OutputObjects = [snapshot],
            };
            var completed = await client.CompleteTaskAsync(
                task.TaskId, result, idempotencyKey: $"complete-{suffix}");
            Check("domain_task_completed",
                completed.Status == TaskStatus.Completed
                && completed.OutputObjects.Count == 1
                && completed.Result?.ObjectChanges.Count == 1,
                $"output={completed.OutputObjects.FirstOrDefault()?.Id}");

            var loaded = await client.GetTaskAsync(task.TaskId);
            Check("domain_task_reload",
                loaded is not null
                && loaded.Status == TaskStatus.Completed
                && loaded.InputObjects.Count == 1
                && loaded.OutputObjects.Count == 1,
                $"status={loaded?.Status}");
        }
        catch (Exception ex)
        {
            Check("unhandled_exception", false, ex.ToString());
        }

        var failed = checks.Any(c => !c.Ok);
        var report = new
        {
            tool = "MockAudioBus",
            appId,
            protocol = client.Platform?.ProtocolVersion,
            mock = true,
            note = "Mock verified only; real WEN Audio Bus integration is still pending.",
            passed = checks.Count(c => c.Ok),
            failed = checks.Count(c => !c.Ok),
            checks = checks.Select(c => new { check = c.Name, ok = c.Ok, detail = c.Detail }),
        };
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"[mock-audio-bus] report: {reportPath}, failed={failed}");
        return failed ? 1 : 0;
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ?.Substring(prefix.Length).Trim('"');
    }
}
