# 源码快照 — WEN Sound Library 的 Platform 接入层（2026-12-03）

> 只读导出，未修改 Library 任何文件；其工作区仍有 16 项未提交改动（AI 分类功能），未触碰。
> 仓库：`E:\项目\WEN Sound Library\Project` @ `0f0b405`（main，工作区有未提交改动）。

## 目录

| # | 文件 | 行数 | sha256 |
|---:|---|---:|---|
| 1 | `src/WENSoundLibrary.Core/Platform/PlatformGateway.cs` | 333 | `fa1f25e7bcda` |
| 2 | `src/WENSoundLibrary.Core/Platform/EventProcessor.cs` | 630 | `ada81b490120` |
| 3 | `src/WENSoundLibrary.Core/Platform/PlatformConstants.cs` | 104 | `d06ff2ee7674` |
| 4 | `src/WENSoundLibrary.Core/Platform/PlatformLocalStore.cs` | 159 | `dc526aa507c3` |
| 5 | `src/WENSoundLibrary.Core/Platform/IPlatformGateway.cs` | 36 | `d611a8591068` |
| 6 | `src/WENSoundLibrary.Core/Platform/PlatformOutboxProcessor.cs` | 238 | `ac0f4914c26a` |

---

## 1. `src/WENSoundLibrary.Core/Platform/PlatformGateway.cs`

- 行数：333 ／ sha256(前12)：`fa1f25e7bcda`
- 作用：离线优先的 Platform 网关：连接/注册/重连/降级都在这里（S1-1 断线失聪就在这）

```csharp
using System.Globalization;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;
using WENSoundLibrary.Core.Common;
using WENSoundLibrary.Core.Data;

namespace WENSoundLibrary.Core.Platform;

/// <summary>
/// Platform 网关（开发单 Stage 6 A / Step5 §2/§5）：
/// 离线优先封装官方 SDK（WEN.Audio.SDK.PlatformClient）。
/// <list type="bullet">
/// <item>StartAsync 失败/超时/管道不存在 → <see cref="ConnectionStateEx.Unavailable"/> + Notice，绝不抛出。</item>
/// <item>断线（IO/管道异常）→ Reconnecting + 指数退避重连（1s→2min 封顶，持续尝试，可取消）。</item>
/// <item>CallAsync 未连接抛 <see cref="PlatformOfflineException"/>；SDK 异常（PlatformCallException）原样透传。</item>
/// <item>StateChanged/Notice 可能在后台线程抛出，调用方负责封送（UI 线程纪律）。</item>
/// </list>
/// </summary>
public sealed class PlatformGateway : IPlatformGateway, IAsyncDisposable
{
    private readonly SdkOptions _options;
    private readonly SettingsRepository _settings;
    private readonly Clock _clock;
    private readonly IAppLog _log;
    private readonly Func<SdkOptions, PlatformClient> _clientFactory;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private ConnectionStateEx _state = ConnectionStateEx.Disconnected;
    private PlatformClient? _client;
    private string? _token;
    private string? _protocolVersion;
    private Task? _reconnectTask;
    private int _reconnectAttempts;
    private CancellationTokenSource _lifetimeCts = new();

    public PlatformGateway(
        SettingsRepository settings,
        Clock? clock = null,
        IAppLog? log = null,
        Func<SdkOptions, PlatformClient>? clientFactory = null,
        SdkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _clock = clock ?? Clock.System;
        _log = log ?? NullAppLog.Instance;
        _clientFactory = clientFactory ?? (static o => new PlatformClient(o));
        _options = options ?? CreateDefaultOptions();
    }

    /// <summary>V1 应用身份（Step5 §2 + 开发单 A：硬编码一次，离开本方法即视为漂移）。</summary>
    public static SdkOptions CreateDefaultOptions() => new()
    {
        ApplicationId = PlatformConstants.ApplicationId,
        DisplayName = PlatformConstants.DisplayName,
        Version = PlatformConstants.AppVersion,
        Kind = ApplicationKind.SoundLibrary,
        Capabilities = PlatformConstants.Capabilities,
        ClientProtocolVersion = PlatformConstants.ClientProtocolVersion,
        ConnectTimeoutMs = 3000,
        AutoStartHost = false,   // V1 不代拉 Host：未运行即降级，本地功能不受影响
    };

    public ConnectionStateEx State => _state;

    public string? ApplicationToken => _token;

    public string? ProtocolVersion => _protocolVersion;

    public event EventHandler<ConnectionStateEx>? StateChanged;

    public event EventHandler<string>? Notice;

    // --------------------------------------------------------------------
    // 生命周期
    // --------------------------------------------------------------------

    public async Task StartAsync(CancellationToken ct)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            switch (_state)
            {
                case ConnectionStateEx.Connected:
                    RaiseNotice("平台已连接。");
                    return;
                case ConnectionStateEx.Connecting:
                case ConnectionStateEx.Reconnecting:
                    return; // 进行中：调用方订阅 StateChanged 即可
            }

            SetState(ConnectionStateEx.Connecting);
            ResetLifetimeToken();
            try
            {
                await ConnectCoreAsync(ct);
                SetState(ConnectionStateEx.Connected);
                _reconnectAttempts = 0;
                RaiseNotice("平台已连接，资产身份与同步功能可用。");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 铁律：失败绝不抛出。置 Unavailable 并让本地功能继续（Step5 §7 降级验证）。
                SetState(ConnectionStateEx.Unavailable);
                RaiseNotice($"Platform 未运行或连接失败（{ex.Message}）：资产身份与同步功能暂不可用，本地功能不受影响。");
                _log.Warn("Platform StartAsync 失败（降级为 Unavailable）。", ex);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            await CancelLifetimeTokenAsync();
            _reconnectTask = null;
            await DisposeClientAsync();
            _token = null;
            _protocolVersion = null;
            SetState(ConnectionStateEx.Disconnected);
            RaiseNotice("平台连接已断开。");
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// 重建生命周期取消源（StopAsync 之后可再次 StartAsync）。
    /// 旧源仅取消不释放：重连锁可能仍在其 token 上等待，提前 Dispose 有竞态；
    /// 未创建 WaitHandle 的 CTS 不占内核资源，统一在 <see cref="DisposeAsync"/> 释放。
    /// </summary>
    private void ResetLifetimeToken()
    {
        var old = _lifetimeCts;
        _lifetimeCts = new CancellationTokenSource();
        old.Cancel();
    }

    private async Task CancelLifetimeTokenAsync()
    {
        try
        {
            await _lifetimeCts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // 已释放：视为已取消。
        }
    }

    // --------------------------------------------------------------------
    // 受控调用
    // --------------------------------------------------------------------

    public async Task<T> CallAsync<T>(Func<PlatformClient, Task<T>> action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        var client = _client;
        if (_state != ConnectionStateEx.Connected || client is null)
        {
            throw new PlatformOfflineException(
                "Platform 未连接，依赖平台的操作暂不可用（本地功能不受影响）。");
        }

        try
        {
            return await action(client);
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            // 断线：不吞异常（调用方需要知道本次调用失败），同时转入重连状态机。
            await EnterReconnectingAsync(ex);
            throw;
        }
    }

    /// <summary>IO/管道类异常判定（PlatformCallException 等协议异常透传，不触发重连状态机）。</summary>
    private static bool IsTransportFailure(Exception ex) =>
        ex is IOException or ObjectDisposedException or TimeoutException;

    private async Task EnterReconnectingAsync(Exception cause)
    {
        if (_state is not (ConnectionStateEx.Connected or ConnectionStateEx.Reconnecting))
        {
            return;
        }

        await DisposeClientAsync();
        SetState(ConnectionStateEx.Reconnecting);
        RaiseNotice($"平台连接中断（{cause.Message}）：正在重连，部分功能暂不可用。");
        _reconnectAttempts = 0;
        EnsureReconnectLoop();
    }

    private void EnsureReconnectLoop()
    {
        if (_reconnectTask is { IsCompleted: false })
        {
            return;
        }

        _reconnectTask = Task.Run(() => ReconnectLoopAsync(_lifetimeCts.Token), _lifetimeCts.Token);
    }

    private async Task ReconnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var delayMs = PlatformConstants.ComputeReconnectDelayMs(_reconnectAttempts);
            _reconnectAttempts++;
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await ConnectCoreAsync(ct);
                SetState(ConnectionStateEx.Connected);
                _reconnectAttempts = 0;
                RaiseNotice("平台重连成功，同步功能恢复。");
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Warn($"Platform 重连失败（第 {_reconnectAttempts.ToString(CultureInfo.InvariantCulture)} 次）。", ex);
                RaiseNotice($"平台重连失败（第 {_reconnectAttempts.ToString(CultureInfo.InvariantCulture)} 次）：{ex.Message}");
            }
        }
    }

    /// <summary>连接 + 注册 + 令牌持久化。失败抛异常由调用方转换状态。</summary>
    private async Task ConnectCoreAsync(CancellationToken ct)
    {
        var client = _clientFactory(_options);
        await client.ConnectAsync(ct);

        _client = client;
        _token = client.Token;
        _protocolVersion = client.Platform?.ProtocolVersion;
        if (!string.IsNullOrEmpty(_token))
        {
            await _settings.SetAsync(PlatformConstants.TokenSettingsKey, _token!, ct);
        }
    }

    private async Task DisposeClientAsync()
    {
        var client = _client;
        _client = null;
        if (client is null)
        {
            return;
        }

        try
        {
            await client.DisposeAsync();
        }
        catch (Exception ex)
        {
            _log.Warn("PlatformClient 释放异常（忽略）。", ex);
        }
    }

    // --------------------------------------------------------------------
    // 事件（线程安全：均在后台线程触发，UI 调用方自行封送）
    // --------------------------------------------------------------------

    private void SetState(ConnectionStateEx state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        var handler = StateChanged;
        if (handler is not null)
        {
            try
            {
                handler(this, state);
            }
            catch (Exception ex)
            {
                _log.Warn("StateChanged 订阅方异常（隔离，不影响状态机）。", ex);
            }
        }
    }

    private void RaiseNotice(string message)
    {
        var handler = Notice;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, message);
        }
        catch (Exception ex)
        {
            _log.Warn("Notice 订阅方异常（隔离）。", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CancelLifetimeTokenAsync();
        await DisposeClientAsync();
        _lifecycleGate.Dispose();
        _lifetimeCts.Dispose();
    }
}
```


---

## 2. `src/WENSoundLibrary.Core/Platform/EventProcessor.cs`

- 行数：630 ／ sha256(前12)：`ada81b490120`
- 作用：事件分派：只 switch 部分类型，其余落 default 后仍 ACK（S2-3），AssetHashUpdated 死分支也在这

```csharp
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PlatformTaskStatus = WEN.Audio.Contracts.TaskStatus;
using WEN.Audio.Contracts;
using ContractsHashStatus = WEN.Audio.Contracts.HashStatus;
using WENSoundLibrary.Core.Common;
using WENSoundLibrary.Core.Data;
using WENSoundLibrary.Core.Models;

namespace WENSoundLibrary.Core.Platform;

/// <summary>事件处理结果（Step5 §4 消费规则的执行语义，供调用方/测试观测）。</summary>
public enum EventProcessOutcome
{
    /// <summary>已应用（含本地无副作用但已正常消费的"无需动作"）。</summary>
    Applied = 0,

    /// <summary>R1：发现序号缺口，事件已缓冲等待补拉，未执行任何动作。</summary>
    DeferredGap,

    /// <summary>R2：sequence ≤ 已 ACK 游标，重复补投跳过。</summary>
    SkippedDuplicateSequence,

    /// <summary>R3：IdempotencyKey 已处理，不重复执行破坏性动作。</summary>
    SkippedIdempotent,

    /// <summary>R4：AssetMoved 本地路径与 OldPath 不一致，跳过（防误改/自重放）。</summary>
    SkippedPathMismatch,

    /// <summary>R4：本地路径已是 NewPath（自重放），无需动作。</summary>
    SkippedAlreadyCurrentPath,

    /// <summary>事件资产本地不存在，跳过并记录原因。</summary>
    SkippedUnknownAsset,

    /// <summary>R5：AssetHashUpdated 非 Computed，不动本地指纹。</summary>
    HashNotComputed,

    /// <summary>R6：资产标记为待确认。</summary>
    FlaggedPendingVerification,

    /// <summary>R7：因果链已处理过，不做二次自动响应。</summary>
    LoopGuardSuppressed,

    /// <summary>无需本地动作（已正常消费，游标推进）。</summary>
    NoActionRequired,
}

/// <summary>
/// 平台事件处理器（Step5 §4 R1-R7 逐条实现）：
/// R1 按 Sequence 升序、缺口缓冲；R2 重复 sequence 跳过；R3 IdempotencyKey 幂等；
/// R4 AssetMoved 核对本地路径；R5 hash 仅 Computed 才更新；R6 PendingVerification 标记；
/// R7 LoopGuard 因果链不做二次自动响应。
/// <para>
/// 订阅封装选择：订阅入口（<see cref="OnPlatformEvent"/> + <see cref="SubscribeAsync"/>）放在本类而非
/// PlatformGateway——网关只负责连接/调用/状态机这一横切面，事件消费策略（R1-R7、游标、幂等表）
/// 全部归属消费者自身，避免网关反过来依赖领域规则。
/// </para>
/// </summary>
public sealed class EventProcessor
{
    private readonly PlatformRepository _store;
    private readonly PlatformLocalStore _local;
    private readonly SettingsRepository _settings;
    private readonly OrganizeTaskClient _taskClient;
    private readonly AudioFileRepository _files;
    private readonly IPlatformGateway? _gateway;
    private readonly Clock _clock;
    private readonly IAppLog _log;

    /// <summary>R1 缺口缓冲（Sequence → 事件），按序补齐后立即消费。</summary>
    private readonly SortedList<long, EventEnvelope> _gapBuffer = new();

    /// <summary>R6 待确认资产（本地文件 ID 集合；幂等，持久化在 settings）。</summary>
    private readonly HashSet<string> _pendingVerification = new(StringComparer.Ordinal);

    public EventProcessor(
        PlatformRepository store,
        PlatformLocalStore local,
        SettingsRepository settings,
        OrganizeTaskClient taskClient,
        AudioFileRepository files,
        IPlatformGateway? gateway = null,
        Clock? clock = null,
        IAppLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(taskClient);
        ArgumentNullException.ThrowIfNull(files);
        _store = store;
        _local = local;
        _settings = settings;
        _taskClient = taskClient;
        _files = files;
        _gateway = gateway;
        _clock = clock ?? Clock.System;
        _log = log ?? NullAppLog.Instance;
    }

    /// <summary>跳过/冲突/重连等人类可读提示（UI 状态区展示，禁止静默失败）。</summary>
    public event EventHandler<string>? Notice;

    /// <summary>R6：待确认资产对应的本地文件 ID 只读集合（UI 标“待确认”，禁止自动合并）。</summary>
    public IReadOnlyCollection<string> PendingVerificationFileIds => _pendingVerification;

    /// <summary>当前等待补拉的缺口数（R1；&gt;0 期间禁止破坏性动作）。</summary>
    public int PendingGapCount => _gapBuffer.Count;

    /// <summary>从 settings 恢复待确认集合（应用启动时调用）。</summary>
    public async Task LoadStateAsync(CancellationToken ct)
    {
        var raw = await _settings.GetAsync(PlatformConstants.PendingVerificationSettingsKey, ct);
        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        try
        {
            var ids = JsonSerializer.Deserialize<string[]>(raw) ?? [];
            _pendingVerification.Clear();
            foreach (var id in ids)
            {
                if (!string.IsNullOrEmpty(id))
                {
                    _pendingVerification.Add(id);
                }
            }
        }
        catch (JsonException ex)
        {
            _log.Warn("PendingVerification 集合反序列化失败（忽略，重建为空）。", ex);
        }
    }

    /// <summary>
    /// 挂到网关的事件订阅（消费入口之一）。断线补投由 SDK 内部处理；
    /// 处理失败不 ACK（SDK 语义），重连后按游标重投，本地幂等表兜底。
    /// </summary>
    public async Task SubscribeAsync(CancellationToken ct = default)
    {
        if (_gateway is null)
        {
            throw new InvalidOperationException("EventProcessor 未注入网关，无法订阅事件流。");
        }

        await _gateway.CallAsync<bool>(
            async client =>
            {
                await client.SubscribeEventsAsync(
                    envelope => ProcessAsync(envelope, CancellationToken.None),
                    ct);
                return true;
            },
            ct);
    }

    /// <summary>SDK 订阅处理器入口（封装在 EventProcessor；内部走同一套 R1-R7 规则）。</summary>
    public Task OnPlatformEvent(EventEnvelope envelope, CancellationToken ct) => ProcessAsync(envelope, ct);

    // --------------------------------------------------------------------
    // 消费主路径（R1-R7）
    // --------------------------------------------------------------------

    public async Task<EventProcessOutcome> ProcessAsync(EventEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var cursor = await _store.GetCursorAsync(PlatformConstants.EventConsumerId, ct);

        // R2：sequence ≤ 已 ACK 游标 → 跳过（重复补投）。
        if (envelope.Sequence <= cursor)
        {
            return EventProcessOutcome.SkippedDuplicateSequence;
        }

        // R3：同 IdempotencyKey 不重复执行破坏性动作（本地登记已处理的 key）。
        if (await _store.IsEventProcessedAsync(envelope.IdempotencyKey, ct))
        {
            await _store.SetCursorAsync(PlatformConstants.EventConsumerId, envelope.Sequence, ct);
            return EventProcessOutcome.SkippedIdempotent;
        }

        // R1：发现缺口 → 缓冲等待补拉；缺口期内禁止破坏性动作。
        if (envelope.Sequence > cursor + 1)
        {
            _gapBuffer[envelope.Sequence] = envelope;
            RaiseNotice($"事件序号缺口（期望 {cursor + 1}，收到 {envelope.Sequence}）：已缓冲等待补拉，期间不执行破坏性动作。");
            return EventProcessOutcome.DeferredGap;
        }

        var outcome = await ApplyAsync(envelope, ct);
        await CommitProcessedAsync(envelope, ct);
        await DrainGapBufferAsync(ct);
        return outcome;
    }

    /// <summary>R1：缺口补齐后按 Sequence 升序消费缓冲。</summary>
    private async Task DrainGapBufferAsync(CancellationToken ct)
    {
        while (true)
        {
            var cursor = await _store.GetCursorAsync(PlatformConstants.EventConsumerId, ct);
            if (!_gapBuffer.TryGetValue(cursor + 1, out var next))
            {
                return;
            }

            _gapBuffer.Remove(cursor + 1);
            var outcome = await ApplyAsync(next, ct);
            await CommitProcessedAsync(next, ct);
            if (outcome == EventProcessOutcome.DeferredGap)
            {
                return;
            }
        }
    }

    /// <summary>登记已处理（幂等表 + 推进游标）。</summary>
    private async Task CommitProcessedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        await _store.MarkEventProcessedAsync(
            envelope.IdempotencyKey, _clock.UtcNowMs(), ct);
        await _store.SetCursorAsync(PlatformConstants.EventConsumerId, envelope.Sequence, ct);
    }

    // --------------------------------------------------------------------
    // R4/R5/R6/R7 + 任务投影
    // --------------------------------------------------------------------

    private async Task<EventProcessOutcome> ApplyAsync(EventEnvelope envelope, CancellationToken ct)
    {
        switch (envelope.EventType)
        {
            case EventType.AssetCreated:
                return await HandleAssetCreatedAsync(envelope, ct);
            case EventType.AssetMoved:
            case EventType.AssetRenamed:
                return await HandleAssetMovedAsync(envelope, ct);
            case EventType.AssetHashUpdated:
                return await HandleAssetHashUpdatedAsync(envelope, ct);
            case EventType.AssetDeleted:
                return await HandleAssetDeletedAsync(envelope, ct);
            case EventType.TaskCreated:
            case EventType.TaskAccepted:
                return await HandleTaskProgressAsync(envelope, ct);
            case EventType.TaskCompleted:
                return await HandleTaskCompletedAsync(envelope, ct);
            case EventType.TaskFailed:
            case EventType.TaskCancelled:
                return await HandleTaskFailedOrCancelledAsync(envelope, ct);
            default:
                return EventProcessOutcome.NoActionRequired;
        }
    }

    private async Task<EventProcessOutcome> HandleAssetCreatedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (Deserialize<AssetCreatedPayload>(envelope.Payload) is not { } payload)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        // R6：PendingVerification 资产 → 待确认集合（禁止自动合并，宪法 4.1）。
        if (payload.Asset.State != AssetState.PendingVerification)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var file = await _local.GetByPlatformAssetIdAsync(payload.Asset.AssetId.Value, ct);
        if (file is null)
        {
            return EventProcessOutcome.SkippedUnknownAsset;
        }

        if (_pendingVerification.Add(file.Id))
        {
            await PersistPendingVerificationAsync(ct);
            RaiseNotice($"资产“{file.FileName}”标记为待确认：请人工核对后再合并（禁止自动合并）。");
        }

        return EventProcessOutcome.FlaggedPendingVerification;
    }

    private async Task<EventProcessOutcome> HandleAssetMovedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (!TryReadLocationChange(envelope, out var assetId, out var oldPath, out var newPath))
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var file = await _local.GetByPlatformAssetIdAsync(assetId.Value, ct);
        if (file is null)
        {
            RaiseNotice($"AssetMoved：本地不存在资产 {assetId}，跳过路径更新。");
            return EventProcessOutcome.SkippedUnknownAsset;
        }

        // R4：本地路径已是新路径 → 自重放，跳过。
        if (string.Equals(file.Path, newPath, StringComparison.OrdinalIgnoreCase))
        {
            return EventProcessOutcome.SkippedAlreadyCurrentPath;
        }

        // R4：本地路径必须与旧路径一致才更新（防自重放/误改）。
        // 旧路径缺失时不做这项校验——不是"放过"，是这条事件没带这个信息（见 TryReadLocationChange）。
        if (!string.IsNullOrEmpty(oldPath)
            && !string.Equals(file.Path, oldPath, StringComparison.OrdinalIgnoreCase))
        {
            RaiseNotice(
                $"AssetMoved 路径不匹配，跳过更新（防误改）：本地 {file.Path}，平台 {oldPath} → {newPath}");
            return EventProcessOutcome.SkippedPathMismatch;
        }

        await _files.UpdatePathAsync(
            file.Id,
            newPath,
            Path.GetFileName(newPath),
            Path.GetExtension(newPath),
            _clock.UtcNowMs(),
            ct);
        return EventProcessOutcome.Applied;
    }

    /// <summary>
    /// 从位置变更事件的载荷里读出「哪个资产、从哪到哪」。
    ///
    /// 必须同时容忍两种形状，它们都真实存在：
    /// <list type="bullet">
    /// <item>资产形状（<c>UpdateAssetLocation</c>）：<c>assetId</c> + <c>oldPath</c> + <c>newPath</c>。</item>
    /// <item>文件形状（v1.2 <c>MoveAssetFile</c>，ADR-012）：<c>fileId</c> + <c>previousPath</c> + <c>newPath</c>，
    /// <b>没有 assetId</b>。</item>
    /// </list>
    ///
    /// ⚠️ 为什么不能只按一种形状 <c>Deserialize&lt;AssetMovedPayload&gt;</c>：文件形状缺
    /// <c>assetId</c>，反序列化直接失败返回 null，于是事件被当成"无需动作"——
    /// 事件到了、游标推进了、本地一个字节没改，日志里也看不出任何异常。
    /// 文件形状的资产身份从信封上的 <see cref="EventEnvelope.AssetId"/> 取（Platform 下发时已填）。
    /// </summary>
    private static bool TryReadLocationChange(
        EventEnvelope envelope,
        out AssetId assetId,
        out string oldPath,
        out string newPath)
    {
        assetId = default!;
        oldPath = string.Empty;
        newPath = string.Empty;

        var payload = envelope.Payload;
        if (payload is null)
        {
            return false;
        }

        // 资产身份：载荷优先，信封兜底（文件形状只有信封上有）。
        if (payload["assetId"]?.GetValue<string>() is { } assetIdText
            && AssetId.TryParse(assetIdText, out var parsedAssetId))
        {
            assetId = parsedAssetId;
        }
        else if (envelope.AssetId is { } envelopeAssetId)
        {
            assetId = envelopeAssetId;
        }
        else
        {
            return false;
        }

        oldPath = ReadString(payload, "oldPath")
            ?? ReadString(payload, "previousPath")
            ?? string.Empty;

        newPath = ReadString(payload, "newPath") ?? string.Empty;

        // 只有文件名、没有完整路径的形状：用已知的一半补齐另一半。
        if (newPath.Length == 0 && payload["newFileName"]?.GetValue<string>() is { Length: > 0 } newFileName
            && oldPath.Length > 0)
        {
            newPath = Path.Combine(Path.GetDirectoryName(oldPath) ?? string.Empty, newFileName);
        }

        if (oldPath.Length == 0 && payload["oldFileName"]?.GetValue<string>() is { Length: > 0 } oldFileName
            && newPath.Length > 0)
        {
            oldPath = Path.Combine(Path.GetDirectoryName(newPath) ?? string.Empty, oldFileName);
        }

        return newPath.Length > 0;
    }

    private static string? ReadString(JsonObject payload, string key) =>
        payload[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : null;

    private async Task<EventProcessOutcome> HandleAssetHashUpdatedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (Deserialize<AssetHashUpdatedPayload>(envelope.Payload) is not { } payload)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        // R5：仅 Status==Computed 更新本地内容指纹（Computed 之前不得用于去重 UI）。
        if (payload.Status != ContractsHashStatus.Computed)
        {
            return EventProcessOutcome.HashNotComputed;
        }

        var file = await _local.GetByPlatformAssetIdAsync(payload.AssetId.Value, ct);
        if (file is null)
        {
            return EventProcessOutcome.SkippedUnknownAsset;
        }

        var hash = PlatformConstants.StripContentIdPrefix(payload.ContentId);
        if (string.IsNullOrEmpty(hash))
        {
            return EventProcessOutcome.HashNotComputed;
        }

        await _files.UpdateHashAsync(
            file.Id, hash, WENSoundLibrary.Core.Models.HashStatus.Computed, _clock.UtcNowMs(), _clock.UtcNowMs(), ct);
        return EventProcessOutcome.Applied;
    }

    private async Task<EventProcessOutcome> HandleAssetDeletedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (Deserialize<AssetDeletedPayload>(envelope.Payload) is not { } payload)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var file = await _local.GetByPlatformAssetIdAsync(payload.AssetId.Value, ct);
        if (file is not null && _pendingVerification.Remove(file.Id))
        {
            await PersistPendingVerificationAsync(ct);
        }

        return EventProcessOutcome.NoActionRequired;
    }

    private async Task<EventProcessOutcome> HandleTaskProgressAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (envelope.TaskId is null || string.IsNullOrEmpty(envelope.TaskId))
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var task = await _store.GetTaskAsync(envelope.TaskId, ct);
        if (task is null)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var status = envelope.EventType == EventType.TaskAccepted
            ? TaskProjectionStatus.Accepted
            : TaskProjectionStatus.Submitted;
        var updated = task with { Status = status, UpdatedAtMs = _clock.UtcNowMs() };
        await _store.UpsertTaskAsync(updated, ct);
        return EventProcessOutcome.Applied;
    }

    private async Task<EventProcessOutcome> HandleTaskCompletedAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (Deserialize<TaskCompletedPayload>(envelope.Payload) is not { } payload)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var taskId = payload.TaskId;
        var task = await _store.GetTaskAsync(taskId, ct);
        if (task is null)
        {
            RaiseNotice($"TaskCompleted：本地不存在任务投影 {taskId}，仅记录不应用。");
            return EventProcessOutcome.SkippedUnknownAsset;
        }

        var result = payload.Result;
        if ((result.Changes.Count == 0 || result.SuccessCount + result.FailureCount + result.SkippedCount == 0)
            && _gateway is not null && _gateway.State == ConnectionStateEx.Connected)
        {
            // Step5 §3.4：结果以 GetTaskResult 拉取为准（事件载荷为空时补拉）。
            try
            {
                var record = await _gateway.CallAsync(client => client.GetTaskAsync(taskId, ct), ct);
                if (record?.Result is not null)
                {
                    result = record.Result;
                }
            }
            catch (Exception ex) when (ex is not PlatformOfflineException)
            {
                RaiseNotice($"TaskCompleted 结果补拉失败（{ex.Message}），使用事件载荷。");
            }
        }

        var completedAt = _clock.UtcNowMs();
        var status = TaskStatusMapper.Map(PlatformTaskStatus.Completed, result);
        var resultJson = JsonSerializer.Serialize(result, JsonDefaults.Wire);

        // 全量投影（状态 + 三类计数 + 结果 JSON 一并落库，避免 UPDATE 遗漏计数列）。
        var updated = task with
        {
            Status = status,
            SuccessCount = result.SuccessCount,
            FailureCount = result.FailureCount,
            SkippedCount = result.SkippedCount,
            ResultJson = resultJson,
            UpdatedAtMs = completedAt,
            CompletedAtMs = completedAt,
        };
        await _store.UpsertTaskAsync(updated, ct);

        await _taskClient.ApplyTaskChangesAsync(task, result, ct);
        return EventProcessOutcome.Applied;
    }

    private async Task<EventProcessOutcome> HandleTaskFailedOrCancelledAsync(EventEnvelope envelope, CancellationToken ct)
    {
        if (envelope.TaskId is null || string.IsNullOrEmpty(envelope.TaskId))
        {
            return EventProcessOutcome.NoActionRequired;
        }

        var task = await _store.GetTaskAsync(envelope.TaskId, ct);
        if (task is null)
        {
            return EventProcessOutcome.NoActionRequired;
        }

        // R7：LoopGuard 因果链——失败/取消后不做二次自动响应（不自动重建/重试任务）；
        // 本地投影继续更新至终态（记账语义，R2/R3 管辖幂等）。
        if (await ShouldSuppressSecondaryResponseAsync(envelope, ct))
        {
            RaiseNotice($"LoopGuard：因果链 {envelope.CausationId} 已处理，不自动重试任务 {task.Id}。");
            return EventProcessOutcome.LoopGuardSuppressed;
        }

        var status = envelope.EventType == EventType.TaskFailed
            ? TaskProjectionStatus.Failed
            : TaskProjectionStatus.Cancelled;
        string? errorJson = null;
        if (Deserialize<TaskFailedPayload>(envelope.Payload) is { } failed)
        {
            errorJson = JsonSerializer.Serialize(failed.Error, JsonDefaults.Wire);
        }

        var updated = task with
        {
            Status = status,
            ErrorJson = errorJson ?? task.ErrorJson,
            UpdatedAtMs = _clock.UtcNowMs(),
            CompletedAtMs = _clock.UtcNowMs(),
        };
        await _store.UpsertTaskAsync(updated, ct);

        // 明示不做二次自动响应：失败任务留给用户在 UI 决定（“可恢复”状态才允许重试）。
        return EventProcessOutcome.Applied;
    }

    // --------------------------------------------------------------------
    // R7 因果链守卫 + R6 持久化
    // --------------------------------------------------------------------

    /// <summary>
    /// R7：LoopGuard 因果链守卫。同一因果链首次见到返回 false 并登记；
    /// 再次见到（重投/衍生事件）返回 true——调用方必须跳过任何二次自动响应
    /// （自动重试、反向写平台等）。本地幂等投影不受影响。
    /// </summary>
    public async Task<bool> ShouldSuppressSecondaryResponseAsync(EventEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (string.IsNullOrEmpty(envelope.CausationId))
        {
            return false;
        }

        var key = CausationKey(envelope.CausationId);
        if (await _store.IsEventProcessedAsync(key, ct))
        {
            return true;
        }

        await _store.MarkEventProcessedAsync(key, _clock.UtcNowMs(), ct);
        return false;
    }

    private static string CausationKey(string causationId) => "causation:" + causationId;

    private async Task PersistPendingVerificationAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_pendingVerification.ToArray());
        await _settings.SetAsync(PlatformConstants.PendingVerificationSettingsKey, json, ct);
    }

    private void RaiseNotice(string message)
    {
        var handler = Notice;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, message);
        }
        catch (Exception ex)
        {
            _log.Warn("Notice 订阅方异常（隔离）。", ex);
        }
    }

    private static T? Deserialize<T>(JsonObject payload)
    {
        try
        {
            return payload.Deserialize<T>(JsonDefaults.Wire);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
```


---

## 3. `src/WENSoundLibrary.Core/Platform/PlatformConstants.cs`

- 行数：104 ／ sha256(前12)：`d06ff2ee7674`
- 作用：身份、能力枚举、重连参数

```csharp
using WEN.Audio.Contracts;
using WENSoundLibrary.Core.Common;

namespace WENSoundLibrary.Core.Platform;

/// <summary>
/// Platform 接入的全局常量（Step5 §2 + 开发单 Stage 6 A）：
/// 应用身份硬编码一次，UI/测试/持久化键全部引用此处，避免散落字面量。
/// </summary>
public static class PlatformConstants
{
    // ---- 应用身份（SdkOptions，禁止漂移） ----
    public const string ApplicationId = "wen.sound-library";
    public const string DisplayName = "WEN Sound Library";
    public const string AppVersion = "1.0.0";

    /// <summary>Cleaner 应用 ID（OrganizeLibrary 任务的唯一目标；禁止直连 Cleaner，Step5 §6）。</summary>
    public const string CleanerApplicationId = "wen.sound-cleaner";

    /// <summary>
    /// 客户端协议版本（CheckCompatibility 用）。
    ///
    /// 直接取内嵌 SDK 的 <see cref="ProtocolVersions.Current"/>，不再手写字符串：
    /// 升级 vendored SDK 时版本号自动跟随，杜绝「SDK 已是 1.2、这里还写着 1.0」的漂移。
    /// </summary>
    public static string ClientProtocolVersion => ProtocolVersions.Current;

    /// <summary>事件消费者 ID（event_cursor 主键；游标按消费者隔离）。</summary>
    public const string EventConsumerId = "wen.sound-library";

    // ---- app_settings 持久化键 ----
    /// <summary>RegisterApplication 返回的令牌。</summary>
    public const string TokenSettingsKey = "platform.application_token";

    /// <summary>用户元数据投影游标（file_user_meta.updated_at_ms 的最大已处理值）。</summary>
    public const string UserMetaProjectionCursorKey = "platform.user_meta_projection_cursor_ms";

    /// <summary>PendingVerification 资产对应的本地文件 ID 集合（R6，JSON 数组持久化）。</summary>
    public const string PendingVerificationSettingsKey = "platform.pending_verification_file_ids";

    // ---- outbox_messages.kind（整数业务类型；Models.Platform.cs 约定在 Platform 阶段定义） ----
    public const int OutboxKindRegisterAsset = 1;
    public const int OutboxKindUpdateMetadata = 2;

    // ---- 幂等键前缀（Step5 §3.1/§3.2） ----
    public const string RegisterIdempotencyPrefix = "lib-reg-";
    public const string UserMetaIdempotencyPrefix = "lib-user-";
    public const string OrganizeIdempotencyPrefix = "lib-organize-";

    /// <summary>哈希校验任务幂等键前缀（V1 唯一真实可用的 Library→Cleaner 自动协作）。</summary>
    public const string HashIdempotencyPrefix = "lib-hash-";

    /// <summary>构造文件注册幂等键：lib-reg-{fileId}-{createdAtMs}（Step5 §3.1）。</summary>
    public static string RegisterIdempotencyKey(string audioFileId, long createdAtMs)
        => $"{RegisterIdempotencyPrefix}{audioFileId}-{createdAtMs.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>构造用户元数据投影幂等键：lib-user-{assetId}-{updatedAtMs}（Step5 §3.2）。</summary>
    public static string UserMetaIdempotencyKey(string platformAssetId, long updatedAtMs)
        => $"{UserMetaIdempotencyPrefix}{platformAssetId}-{updatedAtMs.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>
    /// 构造哈希校验任务幂等键：lib-hash-{fileId}-{createdAtMs}。
    /// 同一文件的同一版本重复提交返回同一任务（宪法 7.3 幂等性）。
    /// </summary>
    public static string HashIdempotencyKey(string audioFileId, long createdAtMs)
        => $"{HashIdempotencyPrefix}{audioFileId}-{createdAtMs.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>
    /// 断线重连退避（毫秒）：1s 起步逐次翻倍，封顶 2min（开发单 A：指数退避 1s→2min 封顶，持续尝试）。
    /// attempt 从 0 开始计数。
    /// </summary>
    public static long ComputeReconnectDelayMs(int attempt)
    {
        var shift = Math.Clamp(attempt, 0, 7);
        return Math.Min(1_000L << shift, 120_000L);
    }

    /// <summary>Library 声明的能力集（ARCHITECTURE §7；Step5 §2 示例中的 Publish 不在 V1 范围，见阶段报告偏差说明）。</summary>
    public static IReadOnlyList<Capability> Capabilities { get; } =
    [
        Capability.Scan,
        Capability.Hash,
        Capability.Search,
        Capability.Preview,
        Capability.Tag,
        Capability.AssetManagement,
        Capability.ImportPlace,
    ];

    /// <summary>去掉 ContentId 的 sha256: 前缀（本地 content_hash 存裸 64 位小写 hex，DATA_MODEL §3）。</summary>
    public static string? StripContentIdPrefix(string? contentIdOrHash)
    {
        if (string.IsNullOrWhiteSpace(contentIdOrHash))
        {
            return null;
        }

        var value = contentIdOrHash.Trim();
        const string prefix = "sha256:";
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? value[prefix.Length..]
            : value;
    }
}
```


---

## 4. `src/WENSoundLibrary.Core/Platform/PlatformLocalStore.cs`

- 行数：159 ／ sha256(前12)：`dc526aa507c3`
- 作用：本地投影（outbox / task_projection / event_cursor）

```csharp
using Microsoft.Data.Sqlite;
using WENSoundLibrary.Core.Data;
using WENSoundLibrary.Core.Models;

namespace WENSoundLibrary.Core.Platform;

/// <summary>
/// Platform 模块所需的本地 SQL 补充（只读投影 + 少量仓储未覆盖的写操作）。
/// 存在原因：audio_files / task_projection 的现有仓储（Stage 1-5 冻结模块，只读）
/// 未提供"按 platform_asset_id 反查 / NotRegistered 流 / user_meta 增量 / 任务改键"能力，
/// 而施工单禁止改动其他模块，故在本模块内以共享连接补齐，语义与现有仓储一致。
/// </summary>
public sealed class PlatformLocalStore
{
    private const string AudioFileColumns =
        "id, library_id, path, file_name, extension, file_size, modified_time_ms, duration_ms, " +
        "sample_rate, channels, bit_depth, bitrate, codec, embedded_meta_json, probe_status, " +
        "probe_error, content_hash, hash_status, hashed_at_ms, platform_asset_id, " +
        "platform_sync_state, favorite, state, fts_rowid, first_seen_at_ms, updated_at_ms, last_seen_scan_id";

    private readonly IDatabase _database;

    public PlatformLocalStore(IDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
    }

    /// <summary>按 Platform Asset ID 反查本地文件（身份纪律：Asset ID 与本地 ID 不互相顶替）。</summary>
    public async Task<AudioFile?> GetByPlatformAssetIdAsync(string platformAssetId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(platformAssetId))
        {
            return null;
        }

        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText = $"SELECT {AudioFileColumns} FROM audio_files WHERE platform_asset_id = $a";
        cmd.Parameters.AddWithValue("$a", platformAssetId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? RowMappers.MapAudioFile(reader) : null;
    }

    /// <summary>尚未注册到平台的本地文件（platform_sync_state=NotRegistered，按创建序，限量流式）。</summary>
    public async Task<IReadOnlyList<AudioFile>> ListNotRegisteredAsync(int limit, CancellationToken ct)
    {
        var clamped = Math.Clamp(limit, 1, 500);
        var result = new List<AudioFile>();
        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText =
            $"SELECT {AudioFileColumns} FROM audio_files WHERE platform_sync_state = 0 " +
            "ORDER BY first_seen_at_ms, id LIMIT $n";
        cmd.Parameters.AddWithValue("$n", clamped);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(RowMappers.MapAudioFile(reader));
        }

        return result;
    }

    /// <summary>
    /// 用户元数据投影增量（Step5 §3.2）：file_user_meta.updated_at_ms 大于游标、
    /// 且已注册到平台（platform_asset_id 非空）的文件，按更新时间升序。
    /// </summary>
    public async Task<IReadOnlyList<UserMetaDelta>> ListUserMetaDeltasAsync(
        long afterUpdatedAtMs,
        int limit,
        CancellationToken ct)
    {
        var clamped = Math.Clamp(limit, 1, 500);
        var result = new List<UserMetaDelta>();
        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText =
            "SELECT m.audio_file_id, f.platform_asset_id, m.updated_at_ms " +
            "FROM file_user_meta m JOIN audio_files f ON f.id = m.audio_file_id " +
            "WHERE m.updated_at_ms > $c AND f.platform_asset_id IS NOT NULL " +
            "ORDER BY m.updated_at_ms, m.audio_file_id LIMIT $n";
        cmd.Parameters.AddWithValue("$c", afterUpdatedAtMs);
        cmd.Parameters.AddWithValue("$n", clamped);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new UserMetaDelta(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt64(2)));
        }

        return result;
    }

    /// <summary>删除任务投影行（WaitingSubmit 占位改键为平台 Task ID 时使用）。</summary>
    public async Task<bool> DeleteTaskAsync(string id, CancellationToken ct)
    {
        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM task_projection WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>按幂等键查找 WaitingSubmit 占位（重复发起同一批次整理时复用/替换）。</summary>
    public async Task<TaskProjection?> FindWaitingSubmitByKeyAsync(string idempotencyKey, CancellationToken ct)
    {
        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText =
            "SELECT id, type, status, target_application_id, correlation_id, idempotency_key, " +
            "input_count, success_count, failure_count, skipped_count, waiting_reason, error_json, " +
            "result_json, created_at_ms, updated_at_ms, completed_at_ms " +
            "FROM task_projection WHERE idempotency_key = $k AND status = 0";
        cmd.Parameters.AddWithValue("$k", idempotencyKey);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapTask(reader) : null;
    }

    /// <summary>整库文件计数（备份 manifest 用；调用方在一致性快照前后等价读取）。</summary>
    public async Task<long> CountAudioFilesAsync(CancellationToken ct)
        => await ScalarAsync("SELECT COUNT(*) FROM audio_files", ct);

    /// <summary>库计数（备份 manifest 用）。</summary>
    public async Task<long> CountLibrariesAsync(CancellationToken ct)
        => await ScalarAsync("SELECT COUNT(*) FROM libraries", ct);

    /// <summary>当前 schema 版本（schema_migrations 的最大版本号，如 0001）。</summary>
    public async Task<long> CurrentSchemaVersionAsync(CancellationToken ct)
        => await ScalarAsync("SELECT COALESCE(MAX(version), 0) FROM schema_migrations", ct);

    private async Task<long> ScalarAsync(string sql, CancellationToken ct)
    {
        await using var cmd = _database.Connection.CreateCommand();
        cmd.CommandText = sql;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull
            ? 0L
            : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static TaskProjection MapTask(SqliteDataReader reader) => new(
        Id: reader.GetString(0),
        Type: reader.GetInt32(1),
        Status: (TaskProjectionStatus)reader.GetInt32(2),
        TargetApplicationId: reader.GetString(3),
        CorrelationId: reader.IsDBNull(4) ? null : reader.GetString(4),
        IdempotencyKey: reader.IsDBNull(5) ? null : reader.GetString(5),
        InputCount: reader.GetInt32(6),
        SuccessCount: reader.GetInt32(7),
        FailureCount: reader.GetInt32(8),
        SkippedCount: reader.GetInt32(9),
        WaitingReason: reader.IsDBNull(10) ? null : reader.GetString(10),
        ErrorJson: reader.IsDBNull(11) ? null : reader.GetString(11),
        ResultJson: reader.IsDBNull(12) ? null : reader.GetString(12),
        CreatedAtMs: reader.GetInt64(13),
        UpdatedAtMs: reader.GetInt64(14),
        CompletedAtMs: reader.IsDBNull(15) ? null : reader.GetInt64(15));
}

/// <summary>用户元数据投影增量行（asset id + 本地更新时间戳作幂等游标）。</summary>
public sealed record UserMetaDelta(string AudioFileId, string PlatformAssetId, long UpdatedAtMs);
```


---

## 5. `src/WENSoundLibrary.Core/Platform/IPlatformGateway.cs`

- 行数：36 ／ sha256(前12)：`d611a8591068`
- 作用：网关接口，决定可替换面

```csharp
namespace WENSoundLibrary.Core.Platform;

/// <summary>对外暴露的平台连接状态（UI 状态规范：Step5 §5，禁止静默失败）。</summary>
public enum ConnectionStateEx
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Unavailable = 4,
}

/// <summary>
/// Platform 网关：封装官方 SDK（WEN.Audio.SDK.PlatformClient）。
/// 铁律：StartAsync 失败绝不抛异常——置 Unavailable 并让本地功能继续（Step5 §7 降级验证）。
/// </summary>
public interface IPlatformGateway
{
    ConnectionStateEx State { get; }
    string? ApplicationToken { get; }
    string? ProtocolVersion { get; }
    event EventHandler<ConnectionStateEx>? StateChanged;
    event EventHandler<string>? Notice;   // 人类可读状态变更说明（UI 状态区展示）

    Task StartAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct);

    /// <summary>受控调用：未连接时抛出 PlatformOfflineException；调用方决定入队或报错。</summary>
    Task<T> CallAsync<T>(Func<WEN.Audio.SDK.PlatformClient, Task<T>> action, CancellationToken ct);
}

/// <summary>平台离线（本地功能不受影响；依赖平台的操作需让用户看到原因）。</summary>
public sealed class PlatformOfflineException : Exception
{
    public PlatformOfflineException(string message) : base(message) { }
}
```


---

## 6. `src/WENSoundLibrary.Core/Platform/PlatformOutboxProcessor.cs`

- 行数：238 ／ sha256(前12)：`ac0f4914c26a`
- 作用：发件箱：CreateAsset 的重试与幂等键

```csharp
using System.Text.Json;
using WEN.Audio.Contracts;
using ContractsHashStatus = WEN.Audio.Contracts.HashStatus;
using WEN.Audio.SDK;
using WENSoundLibrary.Core.Common;
using WENSoundLibrary.Core.Data;
using WENSoundLibrary.Core.Models;

namespace WENSoundLibrary.Core.Platform;

/// <summary>
/// 平台发件箱处理器（Step5 §3.1/§3.2 的在线执行体）：
/// <list type="bullet">
/// <item>RegisterAsset：先 <c>SearchAssets(fileName)</c> 反查，按 path 精确匹配 adopted →
/// 直接落 platform_asset_id=Registered；未命中 → <c>CreateAsset(AssetDraft{...})</c>。</item>
/// <item>UpdateMetadata：<c>UpdateMetadata(assetId, user, idempotencyKey)</c> 投影用户确认元数据；
/// 完成后置 platform_sync_state=Projected。</item>
/// </list>
/// 全部经 <see cref="IPlatformGateway.CallAsync"/> 受控调用（未连接抛 PlatformOfflineException，
/// 由 Worker 留在队列；SDK 异常透传，由 Worker 退避/熔断）。
/// </summary>
public sealed class PlatformOutboxProcessor : IOutboxMessageProcessor
{
    private readonly AudioFileRepository _files;
    private readonly IAppLog _log;

    public PlatformOutboxProcessor(AudioFileRepository files, IAppLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
        _log = log ?? NullAppLog.Instance;
    }

    public bool CanExecute(int kind) =>
        kind is PlatformConstants.OutboxKindRegisterAsset or PlatformConstants.OutboxKindUpdateMetadata;

    public async Task ExecuteAsync(OutboxMessage message, IPlatformGateway gateway, CancellationToken ct)
    {
        switch (message.Kind)
        {
            case PlatformConstants.OutboxKindRegisterAsset:
                await ExecuteRegisterAsync(message, gateway, ct);
                break;
            case PlatformConstants.OutboxKindUpdateMetadata:
                await ExecuteUpdateMetadataAsync(message, gateway, ct);
                break;
            default:
                throw new InvalidOperationException(
                    $"PlatformOutboxProcessor 不能处理 kind={message.Kind.ToString(System.Globalization.CultureInfo.InvariantCulture)}。");
        }
    }

    public async Task OnPermanentFailureAsync(OutboxMessage message, CancellationToken ct)
    {
        // 禁止静默：把本地同步状态置 Error，UI 可提示"平台同步失败，可重试"。
        var fileId = ReadAudioFileId(message.PayloadJson);
        if (fileId is null)
        {
            return;
        }

        try
        {
            await _files.UpdatePlatformAsync(
                fileId, platformAssetId: null, PlatformSyncState.Error,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct);
        }
        catch (Exception ex)
        {
            _log.Warn("永久失败后回写 platform_sync_state=Error 失败（忽略）。", ex);
        }
    }

    /// <summary>从 payload JSON 读取 audioFileId（两种 payload 共有的定位键）。</summary>
    private static string? ReadAudioFileId(string payloadJson)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("audioFileId", out var element)
                ? element.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // --------------------------------------------------------------------
    // RegisterAsset（Step5 §3.1）
    // --------------------------------------------------------------------

    private async Task ExecuteRegisterAsync(OutboxMessage message, IPlatformGateway gateway, CancellationToken ct)
    {
        var payload = PlatformPayloadCodec.Deserialize<RegisterAssetPayload>(message.PayloadJson)
            ?? throw new InvalidOperationException($"RegisterAsset payload 解析失败：{message.IdempotencyKey}");

        var contentHash = PlatformConstants.StripContentIdPrefix(payload.ContentHash);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var asset = await gateway.CallAsync(
            client => AdoptOrCreateAsync(payload, contentHash, client, ct), ct);

        if (asset is null)
        {
            throw new InvalidOperationException(
                $"CreateAsset 未返回资产（file={payload.AudioFileId}）。");
        }

        // ADR-012 文件身份：把「这条资产就在这条路径上」写进平台的 asset_file_map。
        //
        // 为什么必须有这一步：CreateAsset 只写资产快照里的 locations，**不建文件身份**。
        // 没有这一行，别的应用无法按路径反查（GetAssetFileByPath 永远 Found=false），
        // Cleaner 就只能按文件名猜，猜错就把同一条素材认成两条。
        //
        // 为什么失败不推翻注册：资产身份已经拿到手，绑不上只是少了跨应用认领能力；
        // 退回队列重来会把已经成功的注册反复重做。离线仍然抛出（真的没连上，应当重试）。
        try
        {
            await gateway.CallAsync(
                client => client.BindAssetFileAsync(
                    asset.AssetId, payload.Path, contentHash, fileSize: null, ct),
                ct);
        }
        catch (Exception ex) when (ex is not PlatformOfflineException)
        {
            _log.Warn(
                $"登记文件身份失败（file={payload.AudioFileId}，path={payload.Path}）：{ex.Message}。"
                + "资产已注册，但其他应用暂时无法按路径认领它。", ex);
        }

        await _files.UpdatePlatformAsync(payload.AudioFileId, asset.AssetId.Value, PlatformSyncState.Registered, now, ct);
    }

    private static async Task<Asset?> AdoptOrCreateAsync(
        RegisterAssetPayload payload,
        string? contentHash,
        PlatformClient client,
        CancellationToken ct)
    {
        // 1. 反查：SearchAssets(fileName=文件名)，按 path 精确匹配 adopted。
        var page = await client.SearchAssetsAsync(
            new AssetSearchQuery { FileName = payload.FileName, PageSize = 50 }, ct);
        var adopted = MatchAdopted(page, payload.Path);
        if (adopted is not null)
        {
            return adopted;
        }

        // 2. 未命中：CreateAsset（locations + contentHash + user + library refs）。
        var draft = new AssetDraft
        {
            Locations =
            [
                new AssetLocation
                {
                    Path = payload.Path,
                    IsPrimary = true,
                    FileSize = null,
                    State = LocationState.Active,
                },
            ],
            ContentHash = contentHash,
            HashStatus = contentHash is null ? ContractsHashStatus.Pending : ContractsHashStatus.Computed,
            Metadata = new AssetMetadata
            {
                FileName = payload.FileName,
                Extension = System.IO.Path.GetExtension(payload.FileName),
            },
            User = PlatformPayloadCodec.ToUserMetadata(payload.User),
            Libraries =
            [
                new LibraryRef
                {
                    LibraryId = payload.LibraryId,
                    Name = payload.LibraryName,
                    SourceApplicationId = PlatformConstants.ApplicationId,
                },
            ],
            InitialState = AssetState.Available,
        };

        return await client.CreateAssetAsync(draft, ct);
    }

    /// <summary>
    /// 在检索结果中按物理路径精确匹配 adopted 资产（大小写不敏感：Windows 路径语义）。
    /// 无匹配返回 null（调用方走 CreateAsset）。
    /// </summary>
    public static Asset? MatchAdopted(PagedResult<Asset> page, string path)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var asset in page.Items)
        {
            foreach (var location in asset.Locations)
            {
                if (string.Equals(location.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    return asset;
                }
            }
        }

        return null;
    }

    // --------------------------------------------------------------------
    // UpdateMetadata（Step5 §3.2）
    // --------------------------------------------------------------------

    private async Task ExecuteUpdateMetadataAsync(OutboxMessage message, IPlatformGateway gateway, CancellationToken ct)
    {
        var payload = PlatformPayloadCodec.Deserialize<UpdateMetadataPayload>(message.PayloadJson)
            ?? throw new InvalidOperationException($"UpdateMetadata payload 解析失败：{message.IdempotencyKey}");

        if (!AssetId.TryParse(payload.PlatformAssetId, out var assetId))
        {
            throw new InvalidOperationException(
                $"platform_asset_id 非法：{payload.PlatformAssetId}（file={payload.AudioFileId}）");
        }

        var user = PlatformPayloadCodec.ToUserMetadata(payload.User);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await gateway.CallAsync(
            client => client.UpdateMetadataAsync(
                assetId, metadata: null, user: user, idempotencyKey: message.IdempotencyKey, ct),
            ct);

        await _files.UpdatePlatformAsync(
            payload.AudioFileId, payload.PlatformAssetId, PlatformSyncState.Projected, now, ct);
    }
}
```
