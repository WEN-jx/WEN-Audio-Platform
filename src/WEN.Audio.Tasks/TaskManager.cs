using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Events;
using WEN.Audio.Storage;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace WEN.Audio.Tasks;

/// <summary>
/// 跨应用任务管理器：状态机校验 + 持久化 + 事件。
/// 幂等：CompleteTask 同一 IdempotencyKey 返回既有结果。
/// 鉴权：状态推进必须由执行方发起，读取/取消限定发起方与执行方（ADR-014）。
/// </summary>
public sealed class TaskManager
{
    private readonly PlatformDatabase _database;
    private readonly TaskStore _tasks = new();
    private readonly EventStore _events = new();
    private readonly EventDispatcher _dispatcher;

    public TaskManager(PlatformDatabase database, EventDispatcher dispatcher)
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

        var envelope = await _database.WriteAsync(async ctx =>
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

            return await _events.AppendAsync(ctx, EventFactory.Create(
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
                taskId: taskId));
        }, ct);

        await PublishIfAnyAsync(envelope);
        return task;
    }

    public async Task<TaskRecord> AcceptAsync(
        string applicationId, string taskId, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await RequireTaskAsync(ctx, taskId);
            EnsureTarget(existing, applicationId, "accept");
            EnsureTransition(existing, TaskStatus.Accepted);

            return await CommitTransitionAsync(ctx, existing, applicationId,
                t => t with { Status = TaskStatus.Accepted, UpdatedAt = DateTimeOffset.UtcNow },
                EventType.TaskAccepted,
                t => BuildPayload(new TaskAcceptedPayload { TaskId = t.TaskId, ApplicationId = applicationId }));
        }, ct);

        await PublishIfAnyAsync(envelope);
        return task;
    }

    public async Task<TaskRecord> UpdateStatusAsync(
        string applicationId, string taskId, TaskStatus newStatus,
        string? waitingReason = null, CancellationToken ct = default)
    {
        if (newStatus is TaskStatus.Completed or TaskStatus.Failed)
        {
            throw new PlatformException(ErrorCodes.TaskStateIllegal,
                "Use CompleteTask/FailTask for terminal transitions.");
        }

        var eventType = newStatus switch
        {
            TaskStatus.Cancelled => EventType.TaskCancelled,
            TaskStatus.Failed => EventType.TaskFailed,
            _ => EventType.TaskCreated, // 中间状态推进不引入新事件类型，载荷记录目标状态
        };

        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await RequireTaskAsync(ctx, taskId);
            EnsureTarget(existing, applicationId, "update");
            EnsureTransition(existing, newStatus);

            return await CommitTransitionAsync(ctx, existing, applicationId,
                t => t with
                {
                    Status = newStatus,
                    WaitingReason = newStatus == TaskStatus.WaitingForUser ? waitingReason : null,
                    UpdatedAt = DateTimeOffset.UtcNow,
                },
                eventType,
                t => new JsonObject
                {
                    ["taskId"] = t.TaskId,
                    ["status"] = newStatus.ToString(),
                    ["waitingReason"] = waitingReason,
                });
        }, ct);

        await PublishIfAnyAsync(envelope);
        return task;
    }

    public async Task<(TaskRecord Task, TaskResult Result)> CompleteAsync(
        string applicationId, string taskId, TaskResult result, string? idempotencyKey,
        CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await RequireTaskAsync(ctx, taskId);
            EnsureTarget(existing, applicationId, "complete");

            // 幂等：相同键且已完成 → 返回既有结果，不重复发事件
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                var stored = await _events.GetIdempotencyResultAsync(ctx.Connection, idempotencyKey);
                if (stored is not null && existing.Status == TaskStatus.Completed)
                {
                    return (existing, (EventEnvelope?)null);
                }

                await _events.RecordIdempotencyKeyAsync(ctx, idempotencyKey, "task-complete", taskId);
            }

            EnsureTransition(existing, TaskStatus.Completed);

            var now = DateTimeOffset.UtcNow;
            return await CommitTransitionAsync(ctx, existing, applicationId,
                t => t with
                {
                    Status = TaskStatus.Completed,
                    Result = result,
                    OutputObjects = result.OutputObjects,
                    UpdatedAt = now,
                    CompletedAt = now,
                },
                EventType.TaskCompleted,
                t => BuildPayload(new TaskCompletedPayload { TaskId = t.TaskId, Result = result }));
        }, ct);

        await PublishIfAnyAsync(envelope);
        return (task, task.Result ?? result);
    }

    public async Task<TaskRecord> FailAsync(
        string applicationId, string taskId, TaskError error, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await RequireTaskAsync(ctx, taskId);

            // 只有执行方可以判任务失败：发起方若想放弃应走 CancelTask，
            // 否则任何应用都能把别人的任务"改成失败"（ADR-014）。
            EnsureTarget(existing, applicationId, "fail");

            // 幂等：已经是 Failed 时重复上报不报错、不重复发事件，避免客户端重试风暴。
            if (existing.Status == TaskStatus.Failed)
            {
                return (existing, (EventEnvelope?)null);
            }

            EnsureTransition(existing, TaskStatus.Failed);

            var now = DateTimeOffset.UtcNow;
            return await CommitTransitionAsync(ctx, existing, applicationId,
                t => t with
                {
                    Status = TaskStatus.Failed,
                    Error = error,
                    UpdatedAt = now,
                    CompletedAt = now,
                },
                EventType.TaskFailed,
                t => BuildPayload(new TaskFailedPayload { TaskId = t.TaskId, Error = error }));
        }, ct);

        await PublishIfAnyAsync(envelope);
        return task;
    }

    public async Task<TaskRecord> CancelAsync(
        string applicationId, string taskId, string? reason, CancellationToken ct = default)
    {
        var (task, envelope) = await _database.WriteAsync(async ctx =>
        {
            var existing = await RequireTaskAsync(ctx, taskId);

            // 发起方与执行方都可以取消；第三方既不能取消也不能"替别人取消"（ADR-014）。
            EnsureParticipant(existing, applicationId);

            if (existing.Status == TaskStatus.Cancelled)
            {
                return (existing, (EventEnvelope?)null);
            }

            EnsureTransition(existing, TaskStatus.Cancelled);

            var now = DateTimeOffset.UtcNow;
            return await CommitTransitionAsync(ctx, existing, applicationId,
                t => t with { Status = TaskStatus.Cancelled, UpdatedAt = now, CompletedAt = now },
                EventType.TaskCancelled,
                t => BuildPayload(new TaskCancelledPayload { TaskId = t.TaskId, Reason = reason }));
        }, ct);

        await PublishIfAnyAsync(envelope);
        return task;
    }

    /// <summary>读取任务：只有参与方（发起方/执行方）可以读，避免任务内容跨应用泄露。</summary>
    public async Task<TaskRecord> GetForParticipantAsync(
        string applicationId, string taskId, CancellationToken ct = default)
    {
        var task = await GetAsync(taskId, ct) ?? throw PlatformException.TaskNotFound(taskId);
        EnsureParticipant(task, applicationId);
        return task;
    }

    public async Task<TaskRecord?> GetAsync(string taskId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.GetAsync(conn, taskId));

    public async Task<IReadOnlyList<TaskRecord>> ListPendingAsync(
        string targetApplicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.ListPendingAsync(conn, targetApplicationId));

    public async Task<IReadOnlyList<TaskRecord>> ListBySourceAsync(
        string sourceApplicationId, CancellationToken ct = default) =>
        await _database.ReadAsync(conn => _tasks.ListBySourceAsync(conn, sourceApplicationId));

    // ---------------- 内部：五个状态推进会走的同一条路径 ----------------

    /// <summary>
    /// 状态落库 + 事件入库，同一事务提交。调用方负责鉴权与状态机校验，
    /// 这里只保证"改状态"和"发事件"不会一半成功。
    /// </summary>
    private async Task<(TaskRecord Task, EventEnvelope? Envelope)> CommitTransitionAsync(
        WriteContext ctx, TaskRecord current, string eventSourceApplicationId,
        Func<TaskRecord, TaskRecord> mutate, EventType eventType, Func<TaskRecord, JsonObject> payload)
    {
        var updated = mutate(current);
        await _tasks.UpdateAsync(ctx, updated);
        var envelope = EventFactory.Create(
            eventType, eventSourceApplicationId, payload(updated), taskId: updated.TaskId);
        return (updated, await _events.AppendAsync(ctx, envelope));
    }

    private Task PublishIfAnyAsync(EventEnvelope? envelope) =>
        envelope is null ? Task.CompletedTask : _dispatcher.PublishAsync(envelope);

    private async Task<TaskRecord> RequireTaskAsync(WriteContext ctx, string taskId) =>
        await _tasks.GetAsync(ctx.Connection, taskId) ?? throw PlatformException.TaskNotFound(taskId);

    private static void EnsureTransition(TaskRecord task, TaskStatus target)
    {
        if (!TaskStateMachine.CanTransition(task.Status, target))
        {
            throw PlatformException.TaskStateIllegal(task.TaskId, task.Status, target);
        }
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

    private static void EnsureParticipant(TaskRecord task, string applicationId)
    {
        if (string.Equals(task.TargetApplicationId, applicationId, StringComparison.Ordinal) ||
            string.Equals(task.SourceApplicationId, applicationId, StringComparison.Ordinal))
        {
            return;
        }

        throw PlatformException.TaskNotAuthorized(
            task.TaskId, applicationId, task.SourceApplicationId, task.TargetApplicationId);
    }

    private static JsonObject BuildPayload<T>(T payload) =>
        JsonDefaults.ToObject(payload)!;
}
