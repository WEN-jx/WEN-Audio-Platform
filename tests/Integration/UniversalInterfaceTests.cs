using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Integration;

/// <summary>
/// v1.1 通用接口集成测试：以 Audio Bus 域证明 Platform 不只服务资产域。
/// 覆盖：应用域/能力声明、应用发现、通用事件（无 Asset ID）、通用任务（InputObjects）。
/// </summary>
[Collection("Integration")]
public class UniversalInterfaceTests
{
    private readonly IntegrationHostFixture _fixture;

    public UniversalInterfaceTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static SdkOptions AudioBusOptions(string appId = "wen.audio-bus.test") => new()
    {
        ApplicationId = appId,
        DisplayName = "Audio Bus Test",
        Version = "1.1.0",
        Kind = ApplicationKind.AudioBus,
        // 刻意不申请任何 v1.0 资产能力：Audio Bus 不需要 Sound Asset ID。
        Capabilities = [],
        CapabilityDeclarations =
        [
            new CapabilityDeclaration { Name = CapabilityNames.PublishEvent },
            new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
            new CapabilityDeclaration { Name = CapabilityNames.TaskExecutor },
            new CapabilityDeclaration { Name = CapabilityNames.AudioDeviceRead },
            new CapabilityDeclaration { Name = CapabilityNames.AudioDeviceControl },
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
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    private static SdkOptions LibraryOptions(string appId) => new()
    {
        ApplicationId = appId,
        DisplayName = "Library Test",
        Version = "1.1.0",
        Kind = ApplicationKind.SoundLibrary,
        Capabilities = [],
        CapabilityDeclarations = [new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator }],
        Domains =
        [
            new DomainDeclaration
            {
                Domain = PlatformDomains.Asset,
                ObjectTypes = [PlatformObjectTypes.Asset, PlatformObjectTypes.Library],
            },
        ],
        AutoStartHost = false,
        ConnectTimeoutMs = 3000,
    };

    [Fact]
    public async Task AudioBus_Registers_Domain_And_Is_Discoverable()
    {
        var appId = $"wen.audio-bus.discover.{Guid.CreateVersion7():N}";
        await using var client = new PlatformClient(AudioBusOptions(appId));
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        Assert.Equal(ProtocolVersions.Current, info.ProtocolVersion);
        Assert.Equal("1.0", info.MinClientProtocolVersion);
        Assert.Contains(ProtocolFeatures.DomainEvents, info.ProtocolFeatures);
        Assert.Contains(ProtocolFeatures.DomainTasks, info.ProtocolFeatures);
        Assert.Contains(ProtocolFeatures.AudioBus, info.ProtocolFeatures);
        Assert.True(client.SupportsFeature(ProtocolFeatures.DomainEvents));
        Assert.True(client.SupportsMethod(Methods.PublishDomainEvent));

        var apps = await client.ListApplicationsAsync();
        var self = Assert.Single(apps, a => a.ApplicationId == appId);
        Assert.Equal(ApplicationKind.AudioBus, self.Kind);
        Assert.Empty(self.Capabilities);
        Assert.Equal(ProtocolVersions.Current, self.ProtocolVersion);
        var domain = Assert.Single(self.Domains);
        Assert.Equal(PlatformDomains.AudioBus, domain.Domain);
        Assert.Contains(PlatformObjectTypes.AudioDevice, domain.ObjectTypes);
        Assert.Contains(self.CapabilityDeclarations,
            d => d.Name == CapabilityNames.PublishEvent);
        Assert.Contains(self.CapabilityDeclarations,
            d => d.Name == CapabilityNames.AudioDeviceControl);
    }

    [Fact]
    public async Task DomainEvent_Publish_Is_Idempotent_And_Delivered_Without_AssetId()
    {
        var suffix = Guid.CreateVersion7().ToString("N");
        var busId = $"wen.audio-bus.event.{suffix}";
        var libraryId = $"wen.sound-library.event.{suffix}";

        await using var bus = new PlatformClient(AudioBusOptions(busId));
        await bus.ConnectAsync();
        await using var library = new PlatformClient(LibraryOptions(libraryId));
        await library.ConnectAsync();

        var eventName = "audio-bus.device-added";
        var deviceId = $"device-{suffix}";
        var received = new TaskCompletionSource<EventEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliveries = 0;
        await library.SubscribeEventsAsync(env =>
        {
            if (env.EventType == EventType.DomainEvent
                && env.EventName == eventName
                && env.Subject?.Id == deviceId)
            {
                Interlocked.Increment(ref deliveries);
                received.TrySetResult(env);
            }

            return Task.CompletedTask;
        });

        var request = new DomainEventPublishRequest
        {
            Domain = PlatformDomains.AudioBus,
            EventName = eventName,
            Subject = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioDevice,
                Id = deviceId,
                ApplicationId = busId,
                DisplayName = "USB Headset",
            },
            Objects =
            [
                new PlatformObjectRef
                {
                    Domain = PlatformDomains.AudioBus,
                    Type = PlatformObjectTypes.AudioSession,
                    Id = $"session-{suffix}",
                },
            ],
            Payload = new JsonObject
            {
                ["friendlyName"] = "USB Headset",
                ["state"] = "active",
                ["sampleRate"] = 48000,
            },
            IdempotencyKey = $"device-added-{suffix}",
        };

        var published = await bus.PublishDomainEventAsync(request);
        Assert.Equal(EventType.DomainEvent, published.EventType);
        Assert.Equal(PlatformDomains.AudioBus, published.Domain);
        Assert.Equal(eventName, published.EventName);
        Assert.Equal(deviceId, published.Subject?.Id);
        Assert.Equal(SchemaVersions.DomainEvent, published.SchemaVersion);
        Assert.Null(published.AssetId);
        Assert.True(published.Sequence > 0);

        var delivered = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(published.EventId, delivered.EventId);
        Assert.Equal(published.Sequence, delivered.Sequence);
        Assert.Equal("USB Headset", delivered.Payload["friendlyName"]?.GetValue<string>());

        // 同一幂等键重复发布：返回原事件，不新增 sequence，也不重复推送。
        var duplicate = await bus.PublishDomainEventAsync(request);
        Assert.Equal(published.EventId, duplicate.EventId);
        Assert.Equal(published.Sequence, duplicate.Sequence);
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref deliveries));
    }

    [Fact]
    public async Task DomainEvent_Idempotency_Is_Scoped_Per_Application()
    {
        var suffix = Guid.CreateVersion7().ToString("N");
        var busAId = $"wen.audio-bus.a.{suffix}";
        var busBId = $"wen.audio-bus.b.{suffix}";

        await using var busA = new PlatformClient(AudioBusOptions(busAId));
        await busA.ConnectAsync();
        await using var busB = new PlatformClient(AudioBusOptions(busBId));
        await busB.ConnectAsync();

        var sharedKey = $"shared-{suffix}";
        DomainEventPublishRequest Request(string busId, string deviceId) => new()
        {
            Domain = PlatformDomains.AudioBus,
            EventName = "audio-bus.device-added",
            Subject = new PlatformObjectRef
            {
                Domain = PlatformDomains.AudioBus,
                Type = PlatformObjectTypes.AudioDevice,
                Id = deviceId,
                ApplicationId = busId,
            },
            Payload = new JsonObject { ["deviceId"] = deviceId },
            IdempotencyKey = sharedKey,
        };

        var eventA = await busA.PublishDomainEventAsync(Request(busAId, $"device-a-{suffix}"));
        var eventB = await busB.PublishDomainEventAsync(Request(busBId, $"device-b-{suffix}"));

        // 相同业务幂等键在不同应用下相互隔离，不得串事件。
        Assert.NotEqual(eventA.EventId, eventB.EventId);
        Assert.NotEqual(eventA.Sequence, eventB.Sequence);

        var replayA = await busA.PublishDomainEventAsync(Request(busAId, $"device-a-{suffix}"));
        Assert.Equal(eventA.EventId, replayA.EventId);
        Assert.Equal(eventA.Sequence, replayA.Sequence);
    }

    [Fact]
    public async Task DomainTask_Handoff_Uses_ObjectRefs_Instead_Of_AssetIds()
    {
        var suffix = Guid.CreateVersion7().ToString("N");
        var libraryId = $"wen.sound-library.task.{suffix}";
        var busId = $"wen.audio-bus.task.{suffix}";

        await using var library = new PlatformClient(LibraryOptions(libraryId));
        await library.ConnectAsync();
        await using var bus = new PlatformClient(AudioBusOptions(busId));
        await bus.ConnectAsync();

        var routing = new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioRouting,
            Id = $"route-{suffix}",
            DisplayName = "Podcast Routing",
        };
        var snapshot = new PlatformObjectRef
        {
            Domain = PlatformDomains.AudioBus,
            Type = PlatformObjectTypes.AudioSnapshot,
            Id = $"snapshot-{suffix}",
            ApplicationId = busId,
            DisplayName = "Podcast Snapshot",
        };

        var created = await library.CreateDomainTaskAsync(
            targetApplicationId: busId,
            taskName: "audio-bus.capture-snapshot",
            domain: PlatformDomains.AudioBus,
            inputObjects: [routing],
            parameters: new JsonObject { ["name"] = "Podcast Snapshot" },
            idempotencyKey: $"task-{suffix}");

        Assert.Equal(TaskType.DomainTask, created.Type);
        Assert.Equal(PlatformDomains.AudioBus, created.Domain);
        Assert.Equal("audio-bus.capture-snapshot", created.TaskName);
        Assert.Equal(SchemaVersions.DomainTask, created.SchemaVersion);
        Assert.Empty(created.InputAssets);
        Assert.Equal(routing.Id, Assert.Single(created.InputObjects).Id);

        var pending = await bus.ListPendingTasksAsync();
        Assert.Contains(pending, t => t.TaskId == created.TaskId);

        var accepted = await bus.AcceptTaskAsync(created.TaskId);
        Assert.Equal(TaskStatus.Accepted, accepted.Status);
        var running = await bus.UpdateTaskStatusAsync(created.TaskId, TaskStatus.Running);
        Assert.Equal(TaskStatus.Running, running.Status);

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
                    After = new JsonObject { ["path"] = @"C:\snapshots\podcast.json" },
                },
            ],
            OutputObjects = [snapshot],
        };

        var completed = await bus.CompleteTaskAsync(
            created.TaskId, result, idempotencyKey: $"complete-{suffix}");
        Assert.Equal(TaskStatus.Completed, completed.Status);
        Assert.Equal(snapshot.Id, Assert.Single(completed.OutputObjects).Id);
        Assert.Equal("created", Assert.Single(completed.Result!.ObjectChanges).ChangeKind);

        var loaded = await library.GetTaskAsync(created.TaskId);
        Assert.NotNull(loaded);
        Assert.Equal(TaskStatus.Completed, loaded!.Status);
        Assert.Equal("audio-bus.capture-snapshot", loaded.TaskName);
        Assert.Equal(PlatformDomains.AudioBus, loaded.Domain);
        Assert.Empty(loaded.InputAssets);
        Assert.Equal(routing.Id, Assert.Single(loaded.InputObjects).Id);
        Assert.Equal(snapshot.Id, Assert.Single(loaded.OutputObjects).Id);
        Assert.Equal(1, loaded.Result?.SuccessCount);
    }
}
