using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.Service.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.Service.Session;

/// <summary>
/// Orquestrador transacional da sessão DualPlay com rollback garantido, proteção contra ocultação sem ViGEmBus
/// e vinculação automática de áudio HDMI para janelas abertas na TV.
/// </summary>
public sealed class SessionOrchestrator
{
    private readonly IDisplayDiscovery _displayDiscovery;
    private readonly IInputDeviceMonitor _deviceMonitor;
    private readonly IHidCloaker _hidCloaker;
    private readonly IVirtualGamepadService _virtualGamepadService;
    private readonly IInterceptionBridge _interceptionBridge;
    private readonly ITargetInputInjector? _targetInputInjector;
    private readonly IAudioRouter _audioRouter;
    private readonly RecoveryStateStore _recoveryStore;
    private readonly IReadOnlyDictionary<SessionStrategyKind, ISessionHostStrategy> _strategies;
    private readonly ILogger<SessionOrchestrator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private SessionStatus _currentStatus = SessionStatus.Idle();
    private SessionLaunchResult? _activeLaunch;
    private ISessionHostStrategy? _activeStrategy;
    private List<string> _isolatedDeviceIds = new();
    private readonly HashSet<int> _routedAudioPids = new();
    private bool _interceptionStarted;
    private CancellationTokenSource? _audioWatcherCts;
    private Task? _audioWatcherTask;

    public event EventHandler<SessionStatus>? SessionStateChanged;

    public SessionOrchestrator(
        IDisplayDiscovery displayDiscovery,
        IInputDeviceMonitor deviceMonitor,
        IHidCloaker hidCloaker,
        IVirtualGamepadService virtualGamepadService,
        IInterceptionBridge interceptionBridge,
        IAudioRouter audioRouter,
        RecoveryStateStore recoveryStore,
        IEnumerable<ISessionHostStrategy> strategies,
        ILogger<SessionOrchestrator> logger,
        ITargetInputInjector? targetInputInjector = null)
    {
        _displayDiscovery = displayDiscovery;
        _deviceMonitor = deviceMonitor;
        _hidCloaker = hidCloaker;
        _virtualGamepadService = virtualGamepadService;
        _interceptionBridge = interceptionBridge;
        _targetInputInjector = targetInputInjector;
        _audioRouter = audioRouter;
        _recoveryStore = recoveryStore;
        _strategies = strategies.ToDictionary(s => s.Kind);
        _logger = logger;
    }

    public SessionStatus GetCurrentStatus() => _currentStatus;

    public async Task<SessionStatus> StartSessionAsync(DualPlayProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_currentStatus.State is SessionLifecycleState.Active or SessionLifecycleState.Starting)
            {
                throw new InvalidOperationException("Já existe uma sessão DualPlay ativa. Encerre-a antes de iniciar outra.");
            }

            var displays = await _displayDiscovery.GetDisplaysAsync(ct).ConfigureAwait(false);
            var targetDisplay = displays.FirstOrDefault(d =>
                string.Equals(d.Id, profile.TargetDisplayId, StringComparison.OrdinalIgnoreCase))
                ?? displays.FirstOrDefault(d => !d.IsPrimary);

            if (targetDisplay == null)
            {
                throw new InvalidOperationException(
                    "Nenhum monitor secundário (TV) foi encontrado. Conecte uma TV ou selecione um display alvo válido.");
            }

            var sessionId = Guid.NewGuid().ToString("N");
            var connectedDevices = await _deviceMonitor.GetConnectedDevicesAsync(ct).ConfigureAwait(false);
            var assignedDevices = connectedDevices
                .Where(d => profile.AssignedDeviceInstanceIds.Contains(d.DeviceInstanceId, StringComparer.OrdinalIgnoreCase))
                .ToList();

            var assignedIds = profile.AssignedDeviceInstanceIds
                .Select(JsonProfileStore.SanitizeDeviceId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var strategy = ResolveStrategy(profile.Strategy);

            UpdateStatus(new SessionStatus(
                SessionLifecycleState.Starting,
                sessionId,
                targetDisplay.Id,
                profile.TargetAudioEndpointId,
                strategy.Kind,
                assignedIds,
                Array.Empty<int>(),
                null,
                null));

            var cloakedIds = new List<string>();
            var interceptionIds = new List<string>();
            _routedAudioPids.Clear();

            try
            {
                // 1. Grava estado transacional ANTES de aplicar isolamento de hardware
                await _recoveryStore.SaveAsync(new RecoveryState
                {
                    HasPendingRecovery = true,
                    SessionId = sessionId,
                    CloakedDeviceInstanceIds = assignedIds,
                    ActiveStrategy = strategy.Kind
                }, ct).ConfigureAwait(false);

                // 2. Isola gamepads somente quando ViGEmBus está disponível (evita ocultar o controle sem substituto virtual)
                var currentExe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(currentExe) && _virtualGamepadService.IsAvailable)
                {
                    await _hidCloaker.EnsureApplicationWhitelistedAsync(currentExe, ct).ConfigureAwait(false);
                }

                var hasGamepadAssigned = false;
                foreach (var deviceId in assignedIds)
                {
                    var deviceInfo = assignedDevices.FirstOrDefault(d =>
                        string.Equals(d.DeviceInstanceId, deviceId, StringComparison.OrdinalIgnoreCase));

                    if (deviceInfo is null || deviceInfo.IsGamepad)
                    {
                        hasGamepadAssigned = true;
                        if (_virtualGamepadService.IsAvailable)
                        {
                            await _hidCloaker.HideDeviceAsync(deviceId, ct).ConfigureAwait(false);
                            cloakedIds.Add(deviceId);

                            if (deviceInfo?.Category is InputDeviceCategory.GamepadDualSense or InputDeviceCategory.GamepadDualShock4)
                            {
                                await _virtualGamepadService.CreateVirtualDualShock4Async(deviceId, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                await _virtualGamepadService.CreateVirtualXbox360Async(deviceId, ct).ConfigureAwait(false);
                            }
                        }
                    }
                    else if (deviceInfo.IsKeyboardOrMouse && profile.EnableInterceptionForKeyboardMouse)
                    {
                        interceptionIds.Add(deviceInfo.HardwareId);
                    }
                }

                if (hasGamepadAssigned && !_virtualGamepadService.IsAvailable)
                {
                    _logger.LogWarning(
                        "ViGEmBus não está instalado. Controle físico mantido visível no sistema para evitar bloqueio sem substituto virtual.");
                }

                // 3. Inicia host da sessão no Monitor 2 (TV) para obter HWND alvo e PIDs
                _activeStrategy = strategy;
                _activeLaunch = await strategy.StartAsync(profile, targetDisplay, ct).ConfigureAwait(false);
                _targetInputInjector?.SetTarget(_activeLaunch.TargetWindowHandle, targetDisplay);

                // 4. Isola mouse/teclado secundário se solicitado
                if (interceptionIds.Count > 0 && _interceptionBridge.IsAvailable)
                {
                    await _interceptionBridge.StartFilteringAsync(
                        interceptionIds,
                        () => _ = EmergencyStopAsync("Atalho de emergência Interception (Ctrl+Alt+Backspace)"),
                        _targetInputInjector,
                        ct).ConfigureAwait(false);
                    _interceptionStarted = true;
                }

                // 5. Vincula áudio HDMI por PID inicial + watcher automático de janelas abertas na TV
                if (!string.IsNullOrWhiteSpace(profile.TargetAudioEndpointId))
                {
                    if (_activeLaunch.TrackedProcessIds.Count > 0)
                    {
                        foreach (var pid in _activeLaunch.TrackedProcessIds)
                        {
                            _routedAudioPids.Add(pid);
                        }

                        await _audioRouter.BindProcessesToEndpointAsync(
                            _activeLaunch.TrackedProcessIds,
                            profile.TargetAudioEndpointId,
                            ct).ConfigureAwait(false);
                    }

                    if (strategy.Kind != SessionStrategyKind.Simulated)
                    {
                        StartTvWindowAudioWatcher(targetDisplay, profile.TargetAudioEndpointId);
                    }
                }

                _isolatedDeviceIds = cloakedIds;

                // 6. Atualiza recovery state com PIDs/sessão reais
                await _recoveryStore.SaveAsync(new RecoveryState
                {
                    HasPendingRecovery = true,
                    SessionId = sessionId,
                    CloakedDeviceInstanceIds = cloakedIds,
                    InterceptionDeviceIds = interceptionIds,
                    ActiveVirtualGamepadCount = _virtualGamepadService.ActiveCount,
                    RoutedAudioProcessIds = _routedAudioPids.ToList(),
                    ActiveWindowsSessionId = _activeLaunch.WindowsSessionId,
                    ActiveStrategy = strategy.Kind
                }, ct).ConfigureAwait(false);

                var active = new SessionStatus(
                    SessionLifecycleState.Active,
                    sessionId,
                    targetDisplay.Id,
                    profile.TargetAudioEndpointId,
                    strategy.Kind,
                    assignedIds,
                    _routedAudioPids.ToList(),
                    DateTimeOffset.UtcNow,
                    null,
                    _activeLaunch.WindowsSessionId);

                UpdateStatus(active);
                return active;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao iniciar sessão DualPlay {SessionId}. Executando rollback transacional.", sessionId);
                await RollbackInternalAsync(cloakedIds, _routedAudioPids.ToList(), ct).ConfigureAwait(false);
                UpdateStatus(SessionStatus.Idle(ex.Message));
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SessionStatus> StopSessionAsync(CancellationToken ct = default)
    {
        return await StopInternalAsync(reason: null, ct).ConfigureAwait(false);
    }

    public async Task<SessionStatus> EmergencyStopAsync(string reason, CancellationToken ct = default)
    {
        _logger.LogWarning("EmergencyStop acionado: {Reason}", reason);
        return await StopInternalAsync(reason, ct).ConfigureAwait(false);
    }

    private async Task<SessionStatus> StopInternalAsync(string? reason, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_currentStatus.State == SessionLifecycleState.Idle && _activeLaunch == null)
            {
                await _recoveryStore.ClearAsync(ct).ConfigureAwait(false);
                return _currentStatus;
            }

            UpdateStatus(_currentStatus with { State = SessionLifecycleState.Stopping });

            await RollbackInternalAsync(
                _isolatedDeviceIds,
                _routedAudioPids.ToList(),
                ct).ConfigureAwait(false);

            var idle = SessionStatus.Idle(reason);
            UpdateStatus(idle);
            return idle;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RollbackInternalAsync(
        IReadOnlyCollection<string> cloakedDeviceIds,
        IReadOnlyCollection<int> routedPids,
        CancellationToken ct)
    {
        await StopTvWindowAudioWatcherAsync().ConfigureAwait(false);

        try
        {
            _targetInputInjector?.ClearTarget();
            if (_interceptionStarted)
            {
                await _interceptionBridge.StopFilteringAsync(ct).ConfigureAwait(false);
                _interceptionStarted = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao parar Interception durante rollback.");
        }

        try
        {
            await _virtualGamepadService.DestroyAllAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao destruir gamepads virtuais durante rollback.");
        }

        try
        {
            await _hidCloaker.UnhideAllAsync(cloakedDeviceIds, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao reexibir dispositivos no HidHide durante rollback.");
        }

        try
        {
            if (routedPids.Count > 0)
            {
                await _audioRouter.RestoreProcessBindingsAsync(routedPids, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao restaurar roteamento de áudio durante rollback.");
        }

        try
        {
            if (_activeStrategy != null)
            {
                await _activeStrategy.StopAsync(_activeLaunch, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao encerrar estratégia de sessão durante rollback.");
        }
        finally
        {
            _activeStrategy = null;
            _activeLaunch = null;
            _isolatedDeviceIds = new List<string>();
            _routedAudioPids.Clear();
        }

        await _recoveryStore.ClearAsync(ct).ConfigureAwait(false);
    }

    private void StartTvWindowAudioWatcher(DisplayMonitorInfo targetDisplay, string targetAudioEndpointId)
    {
        _audioWatcherCts = new CancellationTokenSource();
        var token = _audioWatcherCts.Token;

        _audioWatcherTask = Task.Run(async () =>
        {
            var selfPid = Environment.ProcessId;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    var pidsOnTv = FindProcessIdsOnDisplay(targetDisplay, selfPid);
                    var newPids = pidsOnTv.Where(pid => _routedAudioPids.Add(pid)).ToList();
                    if (newPids.Count > 0)
                    {
                        await _audioRouter.BindProcessesToEndpointAsync(newPids, targetAudioEndpointId, token)
                            .ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Encerramento normal
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Erro no watcher de áudio para janelas da TV.");
            }
        });
    }

    private async Task StopTvWindowAudioWatcherAsync()
    {
        if (_audioWatcherCts == null)
        {
            return;
        }

        _audioWatcherCts.Cancel();
        if (_audioWatcherTask != null)
        {
            try { await _audioWatcherTask.ConfigureAwait(false); } catch { }
            _audioWatcherTask = null;
        }

        _audioWatcherCts.Dispose();
        _audioWatcherCts = null;
    }

    private static List<int> FindProcessIdsOnDisplay(DisplayMonitorInfo display, int ignorePid)
    {
        var pids = new HashSet<int>();
        if (!OperatingSystem.IsWindows())
        {
            return pids.ToList();
        }

        var minX = display.X;
        var maxX = display.X + display.Width;
        var minY = display.Y;
        var maxY = display.Y + display.Height;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd))
            {
                return true;
            }

            if (!NativeMethods.GetWindowRect(hWnd, out var rect))
            {
                return true;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width < 100 || height < 100)
            {
                return true;
            }

            var centerX = rect.Left + width / 2;
            var centerY = rect.Top + height / 2;
            if (centerX >= minX && centerX < maxX && centerY >= minY && centerY < maxY)
            {
                NativeMethods.GetWindowThreadProcessId(hWnd, out var pid);
                if (pid > 0 && pid != ignorePid)
                {
                    pids.Add((int)pid);
                }
            }

            return true;
        }, IntPtr.Zero);

        return pids.ToList();
    }

    private ISessionHostStrategy ResolveStrategy(SessionStrategyKind requested)
    {
        if (requested != SessionStrategyKind.Auto &&
            _strategies.TryGetValue(requested, out var explicitStrategy) &&
            explicitStrategy.IsSupported())
        {
            return explicitStrategy;
        }

        if (_strategies.TryGetValue(SessionStrategyKind.VirtualDisplayHost, out var virtualDisplay) &&
            virtualDisplay.IsSupported())
        {
            return virtualDisplay;
        }

        if (_strategies.TryGetValue(SessionStrategyKind.RdpLoopback, out var rdp) && rdp.IsSupported())
        {
            return rdp;
        }

        return _strategies[SessionStrategyKind.Simulated];
    }

    private void UpdateStatus(SessionStatus status)
    {
        _currentStatus = status;
        SessionStateChanged?.Invoke(this, status);
    }
}
