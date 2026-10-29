using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Storage;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace WEN.Audio.Tasks;

/// <summary>
/// 跨应用任务管理器：状态机校验 + 持久化 + 事件。
/// 幂等：CompleteTask 同一 IdempotencyKey 返回既有结果。
/// </summary>
public sealed class TaskManager
{
    private readonly PlatformDatabase _database;
    private readonly TaskStore _tasks = new();
    private readonly EventStore _events = new();
    private readonly Events.EventDispatcher _dispatcher;

    public TaskManager(PlatformDatabase database, Events.EventDispatcher dispatcher)
    {
        _database = database;
        _dispatcher = dispatcher;
    }

    public async Task<TaskRecord> CreateAsync(
        string sourceApplicationId, TaskCreateRequest request, CancellationToken ct = default)
    {
        var isDomainTask = request.Type == TaskType.DomainTask || !string.IsNullOrWhiteSpace(request.TaskName);
        if (isDomainTask && string.IsNullOrWhiteSpace(request.TaskName))
        {
            throw PlatformException.Param("taskName is required for a domain task.");
        }

        var taskId = TaskId.New().ToString();
        var now = DateTimeOffset.UtcNow;
        var task = new TaskRecord
        {
            TaskId = taskId,
            Type = request.Type,
            SchemaVersion = request.SchemaVersion
                ?? (isDomainTask ? SchemaVersions.DomainTask : SchemaVersions.Task),
            Domain = request.Domain,
            TaskName = request.TaskName,
            SourceApplicationId = sourceApplicationId,
            TargetApplicationId = request.TargetApplicationId,
            Status = TaskStatus.Created,
            InputAssets = request.InputAssets,
            InputObjects = request.InputObjects,
            Parameters = request.Parameters,
            CorrelationId = request.CorrelationId,
            ParentTaskId = request.ParentTaskId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var stored = await _database.WriteAsync(async ctx =>
        {
            if (!string.IsNullOrEmpty(request.IdempotencyKey))
            {
                if (await _events.IdempotencyKeyExistsAsync(ctx, request.IdempotencyKey))
                {
                    throw new PlatformException(ErrorCodes.TaskIdempotencyConflict,
                        $"Task with idempotency key already exists (task '{taskId}' requested).");
                }

                await _events.RecordIdempotencyKeyAsync(ctx, request.IdempotencyKey, "task", taskId);
            }

            await _tasks.InsertAsync(ctx, task);

            var envelope = Events.EventFactory.Create(
                EventType.TaskCreated, sourceApplicationId,
                BuildPayload(new TaskCreatedPayload
                {
                    TaskId = taskId,
                    Type = request.Type,
                    TargetApplicationId = request.TargetApplicationId,
                    InputAssets = request.InputAssets,
                    Domain = request.Domain,
                    TaskName = request.TaskName,
                    InputObjects = request.InputObjects,
                }),
                taskId: taskId,
                causationId: null);
            return await _events.AppendAsync(ctx, envelope);
        }, ct);

        await _dispatcher.PublishAsync(stored);
        return task;
    }

    public async Task<TaskRecord> AcceptAsync(
        string applicationId, string taskId, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await _tasks.GetAsync(ctx.Connection, taskId)
                ?? throw PlatformException.TaskNotFound(taskId) as Exception;

            if (!string.Equals(existing.TargetApplicationId, applicationId, StringComparison.Ordinal))
            {
                throw new PlatformException(ErrorCodes.TaskNotTargetedAtYou,
                    $"Task '{taskId}' targets '{existing.TargetApplicationId}', not '{applicationId}'.");
            }

            if (!TaskStateMachine.CanTransition(existing.Status, TaskStatus.Accepted))
            {
                throw PlatformException.TaskStateIllegal(taskId, existing.Status, TaskStatus.Accepted);
            }

            var updated = existing with
            {
                Status = TaskStatus.Accepted,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await _tasks.UpdateAsync(ctx, updated);

            var ev = Events.EventFactory.Create(
                EventType.TaskAccepted, applicationId,
                BuildPayload(new TaskAcceptedPayload { TaskId = taskId, ApplicationId = applicationId }),
                taskId: taskId);
            return (updated, await _events.AppendAsync(ctx, ev));
        }, ct);

        await _dispatcher.PublishAsync(envelope);
        return task;
    }

    public async Task<TaskRecord> UpdateStatusAsync(
        string applicationId, string taskId, TaskStatus newStatus,
        string? waitingReason = null, CancellationToken ct = default)
    {
        if (newStatus is TaskStatus.Completed or TaskStatus.Failed)
        {
            throw new PlatformException(ErrorCodes.TaskStateIllegal,
                "Use CompleteTask for Completed/Failed transitions.");
        }

        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await _tasks.GetAsync(ctx.Connection, taskId)
                ?? throw PlatformException.TaskNotFound(taskId) as Exception;

            if (!string.Equals(existing.TargetApplicationId, applicationId, StringComparison.Ordinal))
            {
                throw new PlatformException(ErrorCodes.TaskNotTargetedAtYou,
                    $"Task '{taskId}' targets '{existing.TargetApplicationId}', not '{applicationId}'.");
            }

            if (!TaskStateMachine.CanTransition(existing.Status, newStatus))
            {
                throw PlatformException.TaskStateIllegal(taskId, existing.Status, newStatus);
            }

            var updated = existing with
            {
                Status = newStatus,
                WaitingReason = newStatus == TaskStatus.WaitingForUser ? waitingReason : null,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await _tasks.UpdateAsync(ctx, updated);

            EventType evType = newStatus switch
            {
                TaskStatus.Cancelled => EventType.TaskCancelled,
                TaskStatus.Failed => EventType.TaskFailed,
                _ => EventType.TaskCreated, // 中间状态的推进不产生新事件类型，载荷记录即可
            };

            var payload = new JsonObject
            {
                ["taskId"] = taskId,
                ["status"] = newStatus.ToString(),
                ["waitingReason"] = waitingReason,
            };
            var ev = Events.EventFactory.Create(evType, applicationId, payload, taskId: taskId);
            return (updated, await _events.AppendAsync(ctx, ev));
        }, ct);

        await _dispatcher.PublishAsync(envelope);
        return task;
    }

    public async Task<(TaskRecord Task, TaskResult Result)> CompleteAsync(
        string applicationId, string taskId, TaskResult result, string? idempotencyKey,
        CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await _tasks.GetAsync(ctx.Connection, taskId)
                ?? throw PlatformException.TaskNotFound(taskId) as Exception;

            if (!string.Equals(existing.TargetApplicationId, applicationId, StringComparison.Ordinal))
            {
                throw new PlatformException(ErrorCodes.TaskNotTargetedAtYou,
                    $"Task '{taskId}' targets '{existing.TargetApplicationId}', not '{applicationId}'.");
            }

            // 幂等：相同键且已完成 → 返回既有结果
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                var stored = await _events.GetIdempotencyResultAsync(ctx.Connection, idempotencyKey);
                if (stored is not null && existing.Status == TaskStatus.Completed)
                {
                    return (existing, (EventEnvelope?)null);
                }

                await _events.RecordIdempotencyKeyAsync(ctx, idempotencyKey, "task-complete", taskId);
            }

            if (!TaskStateMachine.CanTransition(existing.Status, WEN.Audio.Contracts.TaskStatus.Completed))
            {
                throw PlatformException.TaskStateIllegal(taskId, existing.Status, WEN.Audio.Contracts.TaskStatus.Completed);
            }

            var updated = existing with
            {
                Status = WEN.Audio.Contracts.TaskStatus.Completed,
                Result = result,
                OutputObjects = result.OutputObjects,
                UpdatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
            };
            await _tasks.UpdateAsync(ctx, updated);

            var ev = Events.EventFactory.Create(
                EventType.TaskCompleted, applicationId,
                BuildPayload(new TaskCompletedPayload { TaskId = taskId, Result = result }),
                taskId: taskId);
            return (updated, (EventEnvelope?)await _events.AppendAsync(ctx, ev));
        }, ct);

        if (envelope is not null)
        {
            await _dispatcher.PublishAsync(envelope);
        }

        return (task, task.Result ?? result);
    }

    public async Task<TaskRecord> FailAsync(
        string applicationId, string taskId, TaskError error, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await _tasks.GetAsync(ctx.Connection, taskId)
                ?? throw PlatformException.TaskNotFound(taskId) as Exception;

            // 只有执行方可以判任务失败：发起方若想放弃应走 CancelTask，
            // 否则任何应用都能把别人的任务"改成失败"（ADR-014）。
            EnsureTarget(existing, applicationId, "fail");

            // 幂等：已经是 Failed 时重复上报不报错、不重复发事件，避免客户端重试风暴。
            if (existing.Status == TaskStatus.Failed)
            {
                return (existing, (EventEnvelope?)null);
            }

            if (!TaskStateMachine.CanTransition(existing.Status, TaskStatus.Failed))
            {
                throw PlatformException.TaskStateIllegal(taskId, existing.Status, TaskStatus.Failed);
            }

            var updated = existing with
            {
                Status = TaskStatus.Failed,
                Error = error,
                UpdatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
            };
            await _tasks.UpdateAsync(ctx, updated);

            var ev = Events.EventFactory.Create(
                EventType.TaskFailed, applicationId,
                BuildPayload(new TaskFailedPayload { TaskId = taskId, Error = error }),
                taskId: taskId);
            return (updated, (EventEnvelope?)await _events.AppendAsync(ctx, ev));
        }, ct);

        if (envelope is not null)
        {
            await _dispatcher.PublishAsync(envelope);
        }

        return task;
    }

    public async Task<TaskRecord> CancelAsync(string applicationId, string taskId, string? reason, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await _tasks.GetAsync(ctx.Connection, taskId)
                ?? throw PlatformException.TaskNotFound(taskId) as Exception;

            // 发起方与执行方都可以取消；第三方既不能取消也不能"替别人取消"（ADR-014）。
            EnsureParticipant(existing, applicationId, "cancel");

            if (existing.Status == TaskStatus.Cancelled)
            {
                return (existing, (EventEnvelope?)null);
            }

            if (!TaskStateMachine.CanTransition(existing.Status, TaskStatus.Cancelled))
            {
                throw PlatformException.TaskStateIllegal(taskId, existing.Status, TaskStatus.Cancelled);
            }

            var updated = existing with
            {
                Status = TaskStatus.Cancelled,
                UpdatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
            };
            await _tasks.UpdateAsync(ctx, updated);

            var ev = Events.EventFactory.Create(
                EventType.TaskCancelled, applicationId,
                BuildPayload(new TaskCancelledPayload { TaskId = taskId, Reason = reason }),
                taskId: taskId);
            return (updated, (EventEnvelope?)await _events.AppendAsync(ctx, ev));
        }, ct);

        if (envelope is not null)
        {
            await _dispatcher.PublishAsync(envelope);
        }

        return task;
    }

    /// <summary>读取任务：只有参与方（发起方/执行方）可以读，避免任务内容跨应用泄露。</summary>
    public async Task<TaskRecord> GetForParticipantAsync(
        string applicationId, string taskId, CancellationToken ct = default)
    {
        var task = await GetAsync(taskId, ct) ?? throw PlatformException.TaskNotFound(taskId) as Exception;
        EnsureParticipant(task, applicationId, "read");
        return task;
    }

    private static void EnsureTarget(TaskRecord task, string applicationId, string action)
    {
        if (string.Equals(task.TargetApplicationId, applicationId, StringComparison.Ordinal))
        {
            return;
        }

        throw new PlatformException(ErrorCodes.TaskNotTargetedAtYou,
            $"Cannot {action} task '{task.TaskId}': it targets '{task.TargetApplicationId}', not '{applicationId}'.");
    }

    private static void EnsureParticipant(TaskRecord task, string applicationId, string action)
    {
        if (string.Equals(task.TargetApplicationId, applicationId, StringComparison.Ordinal) ||
            string.Equals(task.SourceApplicationId, applicationId, StringComparison.Ordinal))
        {
            return;
        }

        throw PlatformException.TaskNotAuthorized(
            task.TaskId, applicationId, task.SourceApplicationId, task.TargetApplicationId);
    }

    public async Task<TaskRecord?> GetAsync(string taskId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.GetAsync(conn, taskId));

    public async Task<IReadOnlyList<TaskRecord>> ListPendingAsync(
        string targetApplicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.ListPendingAsync(conn, targetApplicationId));

    public async Task<IReadOnlyList<TaskRecord>> ListBySourceAsync(
        string sourceApplicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.ListBySourceAsync(conn, sourceApplicationId));

    private static JsonObject BuildPayload<T>(T payload) =>
        JsonNode.Parse(JsonSerializer.Serialize(payload, JsonDefaults.Wire))!.AsObject();
}
