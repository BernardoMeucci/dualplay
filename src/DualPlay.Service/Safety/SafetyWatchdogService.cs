using DualPlay.Core.Abstractions;
using DualPlay.Core.Contracts;
using DualPlay.Core.Ipc;
using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.Service.Interop;
using DualPlay.Service.Session;
using Microsoft.Extensions.Logging;

namespace DualPlay.Service.Safety;

/// <summary>
/// Watchdog de segurança responsável por recuperar hardware após crash/queda de energia
/// e encerrar a sessão caso a UI perca o heartbeat.
/// </summary>
public sealed class SafetyWatchdogService
{
    private readonly RecoveryStateStore _recoveryStore;
    private readonly IHidCloaker _hidCloaker;
    private readonly IVirtualGamepadService _virtualGamepadService;
    private readonly IInterceptionBridge _interceptionBridge;
    private readonly IAudioRouter _audioRouter;
    private readonly SessionOrchestrator _orchestrator;
    private readonly ILogger<SafetyWatchdogService> _logger;

    private DateTimeOffset _lastHeartbeatUtc = DateTimeOffset.UtcNow;
    private readonly object _heartbeatLock = new();

    public event EventHandler<WatchdogAlertDto>? WatchdogAlertRaised;

    public SafetyWatchdogService(
        RecoveryStateStore recoveryStore,
        IHidCloaker hidCloaker,
        IVirtualGamepadService virtualGamepadService,
        IInterceptionBridge interceptionBridge,
        IAudioRouter audioRouter,
        SessionOrchestrator orchestrator,
        ILogger<SafetyWatchdogService> logger)
    {
        _recoveryStore = recoveryStore;
        _hidCloaker = hidCloaker;
        _virtualGamepadService = virtualGamepadService;
        _interceptionBridge = interceptionBridge;
        _audioRouter = audioRouter;
        _orchestrator = orchestrator;
        _logger = logger;
    }

    public void RecordHeartbeat(string? sessionId = null)
    {
        lock (_heartbeatLock)
        {
            _lastHeartbeatUtc = DateTimeOffset.UtcNow;
        }

        _ = sessionId;
    }

    public async Task RecoverPendingStateAsync(CancellationToken ct = default)
    {
        var state = await _recoveryStore.LoadAsync(ct).ConfigureAwait(false);
        if (!state.HasPendingRecovery)
        {
            return;
        }

        _logger.LogWarning(
            "Estado pendente detectado em recovery_state.json (Sessão {SessionId}). Executando rollback automático.",
            state.SessionId);

        await _interceptionBridge.StopFilteringAsync(ct).ConfigureAwait(false);
        await _virtualGamepadService.DestroyAllAsync(ct).ConfigureAwait(false);
        await _hidCloaker.UnhideAllAsync(state.CloakedDeviceInstanceIds, ct).ConfigureAwait(false);

        if (state.RoutedAudioProcessIds.Count > 0)
        {
            await _audioRouter.RestoreProcessBindingsAsync(state.RoutedAudioProcessIds, ct).ConfigureAwait(false);
        }

        if (state.ActiveWindowsSessionId is > 0 && state.ActiveStrategy == SessionStrategyKind.RdpLoopback)
        {
            NativeMethods.WTSLogoffSession(IntPtr.Zero, state.ActiveWindowsSessionId.Value, bWait: false);
        }

        await _recoveryStore.ClearAsync(ct).ConfigureAwait(false);

        WatchdogAlertRaised?.Invoke(
            this,
            new WatchdogAlertDto(
                "Warning",
                $"Watchdog recuperou {state.CloakedDeviceInstanceIds.Count} dispositivo(s) após encerramento inesperado.",
                DateTimeOffset.UtcNow));
    }

    public async Task<bool> EvaluateHeartbeatAsync(DateTimeOffset nowUtc, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var status = _orchestrator.GetCurrentStatus();
        if (status.State != SessionLifecycleState.Active)
        {
            return false;
        }

        DateTimeOffset lastSeen;
        lock (_heartbeatLock)
        {
            lastSeen = _lastHeartbeatUtc;
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(IpcConstants.WatchdogHeartbeatTimeoutMs);
        if (nowUtc - lastSeen <= effectiveTimeout)
        {
            return false;
        }

        const string message = "Watchdog encerrou a sessão DualPlay por perda de heartbeat da interface.";
        _logger.LogWarning(message);
        await _orchestrator.EmergencyStopAsync(message, ct).ConfigureAwait(false);

        WatchdogAlertRaised?.Invoke(
            this,
            new WatchdogAlertDto("Critical", message, nowUtc));

        return true;
    }
}
