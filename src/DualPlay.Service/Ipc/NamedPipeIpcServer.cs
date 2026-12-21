using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Contracts;
using DualPlay.Core.Ipc;
using DualPlay.Core.Storage;
using DualPlay.InputRouter.Focus;
using DualPlay.Service.Safety;
using DualPlay.Service.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DualPlay.Service.Ipc;

/// <summary>
/// Servidor Named Pipes (\\.\pipe\DualPlayIPC) para comandos da UI e push de eventos assíncronos.
/// </summary>
public sealed class NamedPipeIpcServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly bool _applyRestrictedAcl;
    private readonly IDisplayDiscovery _displayDiscovery;
    private readonly IInputDeviceMonitor _deviceMonitor;
    private readonly IAudioRouter _audioRouter;
    private readonly IHidCloaker _hidCloaker;
    private readonly IVirtualGamepadService _virtualGamepad;
    private readonly IInterceptionBridge _interceptionBridge;
    private readonly JsonProfileStore _profileStore;
    private readonly SessionOrchestrator _orchestrator;
    private readonly SafetyWatchdogService _watchdog;
    private readonly GameFocusHookManager _focusHookManager;
    private readonly ILogger<NamedPipeIpcServer> _logger;

    private readonly ConcurrentDictionary<Guid, PipeClientConnection> _clients = new();
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    public NamedPipeIpcServer(
        IDisplayDiscovery displayDiscovery,
        IInputDeviceMonitor deviceMonitor,
        IAudioRouter audioRouter,
        IHidCloaker hidCloaker,
        IVirtualGamepadService virtualGamepad,
        IInterceptionBridge interceptionBridge,
        JsonProfileStore profileStore,
        SessionOrchestrator orchestrator,
        SafetyWatchdogService watchdog,
        ILogger<NamedPipeIpcServer> logger,
        string pipeName = IpcConstants.DefaultPipeName,
        bool applyRestrictedAcl = true,
        GameFocusHookManager? focusHookManager = null)
    {
        _displayDiscovery = displayDiscovery;
        _deviceMonitor = deviceMonitor;
        _audioRouter = audioRouter;
        _hidCloaker = hidCloaker;
        _virtualGamepad = virtualGamepad;
        _interceptionBridge = interceptionBridge;
        _profileStore = profileStore;
        _orchestrator = orchestrator;
        _watchdog = watchdog;
        _logger = logger;
        _pipeName = pipeName;
        _applyRestrictedAcl = applyRestrictedAcl;
        _focusHookManager = focusHookManager ?? new GameFocusHookManager(NullLogger<GameFocusHookManager>.Instance);

        _deviceMonitor.DeviceConnected += OnDeviceConnected;
        _deviceMonitor.DeviceDisconnected += OnDeviceDisconnected;
        _orchestrator.SessionStateChanged += OnSessionStateChanged;
        _watchdog.WatchdogAlertRaised += OnWatchdogAlertRaised;
    }

    public void Start()
    {
        if (_acceptLoopTask != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null)
        {
            return;
        }

        _cts.Cancel();

        foreach (var client in _clients.Values)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }

        _clients.Clear();

        if (_acceptLoopTask != null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Encerramento esperado
            }
        }

        _cts.Dispose();
        _cts = null;
        _acceptLoopTask = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var serverStream = CreateServerStream();
            try
            {
                await serverStream.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var clientId = Guid.NewGuid();
                var connection = new PipeClientConnection(clientId, serverStream);
                _clients[clientId] = connection;
                _ = Task.Run(() => HandleClientAsync(connection, ct), ct);
            }
            catch (OperationCanceledException)
            {
                await serverStream.DisposeAsync().ConfigureAwait(false);
                break;
            }
            catch (Exception ex)
            {
                await serverStream.DisposeAsync().ConfigureAwait(false);
                _logger.LogWarning(ex, "Erro ao aceitar conexão no Named Pipe {PipeName}.", _pipeName);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    private NamedPipeServerStream CreateServerStream()
    {
        if (_applyRestrictedAcl && OperatingSystem.IsWindows())
        {
            try
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));

                return NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0,
                    0,
                    security);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Fallback para PipeSecurity padrão ao criar pipe {PipeName}.", _pipeName);
            }
        }

        return new NamedPipeServerStream(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    private async Task HandleClientAsync(PipeClientConnection client, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && client.Stream.IsConnected)
            {
                var request = await PipeMessageFraming.ReadEnvelopeAsync(client.Stream, ct).ConfigureAwait(false);
                if (request == null)
                {
                    break;
                }

                var response = await DispatchRequestAsync(request, ct).ConfigureAwait(false);
                await client.SendAsync(response, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Desligamento normal
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Conexão IPC {ClientId} encerrada.", client.Id);
        }
        finally
        {
            _clients.TryRemove(client.Id, out _);
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<IpcEnvelope> DispatchRequestAsync(IpcEnvelope request, CancellationToken ct)
    {
        try
        {
            switch (request.Name)
            {
                case IpcCommandNames.GetSystemSnapshot:
                {
                    var displays = await _displayDiscovery.GetDisplaysAsync(ct).ConfigureAwait(false);
                    var devices = await _deviceMonitor.GetConnectedDevicesAsync(ct).ConfigureAwait(false);
                    var audio = await _audioRouter.GetOutputEndpointsAsync(ct).ConfigureAwait(false);

                    var snapshot = new SystemSnapshotDto(
                        displays,
                        devices,
                        audio,
                        _orchestrator.GetCurrentStatus(),
                        _hidCloaker.IsAvailable,
                        _virtualGamepad.IsAvailable,
                        _interceptionBridge.IsAvailable);

                    return IpcEnvelope.CreateResponse(request.MessageId, request.Name, snapshot);
                }

                case IpcCommandNames.GetProfiles:
                {
                    var profiles = await _profileStore.LoadAsync(ct).ConfigureAwait(false);
                    return IpcEnvelope.CreateResponse(request.MessageId, request.Name, profiles);
                }

                case IpcCommandNames.SaveProfile:
                {
                    var payload = request.DeserializePayload<SaveProfileRequest>()
                        ?? throw new InvalidOperationException("Payload SaveProfileRequest ausente.");
                    await _profileStore.SaveProfileAsync(payload.Profile, ct).ConfigureAwait(false);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, "Perfil salvo com sucesso."));
                }

                case IpcCommandNames.StartSession:
                {
                    var payload = request.DeserializePayload<StartSessionRequest>()
                        ?? throw new InvalidOperationException("Payload StartSessionRequest ausente.");
                    _watchdog.RecordHeartbeat(null);
                    var status = await _orchestrator.StartSessionAsync(payload.Profile, ct).ConfigureAwait(false);
                    var msg = !_virtualGamepad.IsAvailable && payload.Profile.AssignedDeviceInstanceIds.Count > 0
                        ? "Sessão iniciada na TV (aviso: ViGEmBus não instalado — controle mantido visível sem virtualização; instale via Pré-requisitos)."
                        : "Sessão DualPlay iniciada na TV.";
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, msg, status));
                }

                case IpcCommandNames.StopSession:
                {
                    _focusHookManager.DetachAll();
                    var status = await _orchestrator.StopSessionAsync(ct).ConfigureAwait(false);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, "Sessão DualPlay encerrada.", status));
                }

                case IpcCommandNames.EmergencyStop:
                {
                    _focusHookManager.DetachAll();
                    var status = await _orchestrator.EmergencyStopAsync("Atalho de emergência acionado pela UI.", ct)
                        .ConfigureAwait(false);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, "Sessão encerrada imediatamente (emergência).", status));
                }

                case IpcCommandNames.Heartbeat:
                {
                    var hb = request.DeserializePayload<HeartbeatRequest>();
                    _watchdog.RecordHeartbeat(hb?.SessionId);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, "Heartbeat registrado.", _orchestrator.GetCurrentStatus()));
                }

                case IpcCommandNames.BindAudioProcess:
                {
                    var req = request.DeserializePayload<BindAudioProcessRequest>()
                        ?? throw new InvalidOperationException("Payload BindAudioProcessRequest ausente.");
                    await _audioRouter.BindProcessesToEndpointAsync(new[] { req.ProcessId }, req.AudioEndpointId, ct)
                        .ConfigureAwait(false);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, $"Áudio do PID {req.ProcessId} vinculado à TV."));
                }

                case IpcCommandNames.AttachFocusHook:
                {
                    var req = request.DeserializePayload<AttachFocusHookRequest>()
                        ?? throw new InvalidOperationException("Payload AttachFocusHookRequest ausente.");
                    var hookDllPath = Path.Combine(AppContext.BaseDirectory, "DualPlay.FocusHook.dll");
                    var attachResult = _focusHookManager.AttachToProcess(req.ProcessId, hookDllPath);
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(attachResult.Attached, attachResult.Message));
                }

                case IpcCommandNames.DetachAllFocusHooks:
                {
                    _focusHookManager.DetachAll();
                    return IpcEnvelope.CreateResponse(
                        request.MessageId,
                        request.Name,
                        new OperationResultDto(true, "Todos os Focus Hooks foram desacoplados."));
                }

                case IpcCommandNames.CheckPrerequisites:
                {
                    var items = new List<PrerequisiteItem>
                    {
                        new("vigembus", "ViGEmBus Driver", _virtualGamepad.IsAvailable, true, false, null,
                            _virtualGamepad.IsAvailable ? "Ativo" : "Não encontrado", "ViGEm.ViGEmBus"),
                        new("hidhide", "HidHide Driver", _hidCloaker.IsAvailable, true, false, null,
                            _hidCloaker.IsAvailable ? "Ativo" : "Não encontrado", "Nefarius.HidHide"),
                        new("interception", "Interception Driver (Mouse/Teclado)", _interceptionBridge.IsAvailable, false, true, null,
                            _interceptionBridge.IsAvailable ? "Ativo" : "Opcional não instalado", null)
                    };

                    var report = new PrerequisiteReport(
                        DateTimeOffset.UtcNow,
                        items.Where(i => i.IsRequired).All(i => i.IsInstalled),
                        false,
                        items);

                    return IpcEnvelope.CreateResponse(request.MessageId, request.Name, report);
                }

                default:
                    return IpcEnvelope.CreateError(request.MessageId, request.Name, $"Comando IPC desconhecido: {request.Name}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao processar comando IPC {Command}.", request.Name);
            return IpcEnvelope.CreateError(request.MessageId, request.Name, ex.Message);
        }
    }

    private void OnDeviceConnected(object? sender, Core.Models.InputDeviceInfo device)
    {
        _ = BroadcastEventAsync(IpcEnvelope.CreateEvent(
            IpcEventNames.DeviceConnected,
            new DeviceChangedEventDto(device, DateTimeOffset.UtcNow)));
    }

    private void OnDeviceDisconnected(object? sender, Core.Models.InputDeviceInfo device)
    {
        _ = BroadcastEventAsync(IpcEnvelope.CreateEvent(
            IpcEventNames.DeviceDisconnected,
            new DeviceChangedEventDto(device, DateTimeOffset.UtcNow)));
    }

    private void OnSessionStateChanged(object? sender, Core.Models.SessionStatus status)
    {
        _ = BroadcastEventAsync(IpcEnvelope.CreateEvent(IpcEventNames.SessionStateChanged, status));
    }

    private void OnWatchdogAlertRaised(object? sender, WatchdogAlertDto alert)
    {
        _ = BroadcastEventAsync(IpcEnvelope.CreateEvent(IpcEventNames.WatchdogAlert, alert));
    }

    private async Task BroadcastEventAsync(IpcEnvelope envelope)
    {
        foreach (var client in _clients.Values)
        {
            if (!client.Stream.IsConnected)
            {
                continue;
            }

            try
            {
                await client.SendAsync(envelope, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Cliente desconectado será removido no loop de leitura
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _deviceMonitor.DeviceConnected -= OnDeviceConnected;
        _deviceMonitor.DeviceDisconnected -= OnDeviceDisconnected;
        _orchestrator.SessionStateChanged -= OnSessionStateChanged;
        _watchdog.WatchdogAlertRaised -= OnWatchdogAlertRaised;
        await StopAsync().ConfigureAwait(false);
    }

    private sealed class PipeClientConnection : IAsyncDisposable
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public Guid Id { get; }
        public NamedPipeServerStream Stream { get; }

        public PipeClientConnection(Guid id, NamedPipeServerStream stream)
        {
            Id = id;
            Stream = stream;
        }

        public async Task SendAsync(IpcEnvelope envelope, CancellationToken ct)
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Stream.IsConnected)
                {
                    await PipeMessageFraming.WriteEnvelopeAsync(Stream, envelope, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _writeLock.Dispose();
            await Stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
