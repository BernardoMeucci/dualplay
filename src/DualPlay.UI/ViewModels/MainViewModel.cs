using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DualPlay.Core.Contracts;
using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.InputRouter.Discovery;
using DualPlay.InputRouter.Focus;
using DualPlay.Setup.Checks;
using DualPlay.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using WinForms = System.Windows.Forms;

namespace DualPlay.UI.ViewModels;

public sealed partial class DeviceItemViewModel : ObservableObject
{
    public InputDeviceInfo Device { get; }

    public string DeviceInstanceId => Device.DeviceInstanceId;
    public string FriendlyName => Device.FriendlyName;
    public string TransportLabel => Device.Transport.ToString().ToUpperInvariant();
    public string CategoryIcon => Device.Category switch
    {
        InputDeviceCategory.GamepadXbox => "🎮 Xbox",
        InputDeviceCategory.GamepadDualSense => "🎮 DualSense",
        InputDeviceCategory.GamepadDualShock4 => "🎮 DS4",
        InputDeviceCategory.GamepadGeneric => "🕹️ Gamepad",
        InputDeviceCategory.Mouse => "🖱️ Mouse",
        InputDeviceCategory.Keyboard => "⌨️ Teclado",
        _ => "🔌 HID"
    };

    [ObservableProperty]
    private bool _isAssignedToTv;

    public DeviceItemViewModel(InputDeviceInfo device, bool isAssignedToTv)
    {
        Device = device;
        _isAssignedToTv = isAssignedToTv;
    }
}

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly NamedPipeIpcClient _ipcClient;
    private readonly JsonProfileStore _profileStore;
    private readonly PrerequisiteChecker _prerequisiteChecker;
    private DualPlayProfile _activeProfile = new();

    public ObservableCollection<DisplayMonitorInfo> Displays { get; } = new();
    public ObservableCollection<DisplayMonitorInfo> SecondaryDisplays { get; } = new();
    public ObservableCollection<AudioEndpointInfo> AudioEndpoints { get; } = new();
    public ObservableCollection<DeviceItemViewModel> AvailableDevices { get; } = new();
    public ObservableCollection<DeviceItemViewModel> TvAssignedDevices { get; } = new();
    public ObservableCollection<TvWindowCandidate> DetectedGameWindows { get; } = new();

    public IReadOnlyList<TvLauncherKind> AvailableLaunchers { get; } = Enum.GetValues<TvLauncherKind>();
    public IReadOnlyList<SessionStrategyKind> AvailableStrategies { get; } = Enum.GetValues<SessionStrategyKind>();

    [ObservableProperty]
    private DisplayMonitorInfo? _primaryDisplay;

    [ObservableProperty]
    private DisplayMonitorInfo? _selectedTvDisplay;

    [ObservableProperty]
    private AudioEndpointInfo? _selectedAudioEndpoint;

    [ObservableProperty]
    private TvLauncherKind _selectedLauncher = TvLauncherKind.SteamBigPicture;

    [ObservableProperty]
    private SessionStrategyKind _selectedStrategy = SessionStrategyKind.Auto;

    [ObservableProperty]
    private bool _enableInterceptionForKeyboardMouse;

    [ObservableProperty]
    private bool _lockCursorToPrimaryMonitor;

    [ObservableProperty]
    private bool _keepTvGameFocusedInBackground = true;

    [ObservableProperty]
    private string _detectedTvGameLabel = "Nenhum jogo detectado na TV";

    [ObservableProperty]
    private TvWindowCandidate? _selectedTargetGame;

    [ObservableProperty]
    private bool _isFocusKeeperAttached;

    [ObservableProperty]
    private bool _isServiceConnected;

    [ObservableProperty]
    private bool _isSessionActive;

    [ObservableProperty]
    private string _statusMessage = "Conectando ao DualPlay Service...";

    [ObservableProperty]
    private string _primaryActionLabel = "Ativar Modo DualPlay";

    [ObservableProperty]
    private string _prerequisitesSummary = "Verificando drivers...";

    public event EventHandler<bool>? SessionActiveChanged;
    public event EventHandler? CursorGuardConfigChanged;
    public event EventHandler? TargetGameConfigChanged;

    partial void OnLockCursorToPrimaryMonitorChanged(bool value)
    {
        CursorGuardConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnKeepTvGameFocusedInBackgroundChanged(bool value)
    {
        TargetGameConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedTargetGameChanged(TvWindowCandidate? value)
    {
        TargetGameConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedTvDisplayChanged(DisplayMonitorInfo? value)
    {
        CursorGuardConfigChanged?.Invoke(this, EventArgs.Empty);
        TargetGameConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnPrimaryDisplayChanged(DisplayMonitorInfo? value)
    {
        CursorGuardConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    public MainViewModel()
        : this(new NamedPipeIpcClient(), new JsonProfileStore(), new PrerequisiteChecker())
    {
    }

    public MainViewModel(
        NamedPipeIpcClient ipcClient,
        JsonProfileStore profileStore,
        PrerequisiteChecker prerequisiteChecker)
    {
        _ipcClient = ipcClient;
        _profileStore = profileStore;
        _prerequisiteChecker = prerequisiteChecker;

        _ipcClient.ConnectionStateChanged += (_, connected) => IsServiceConnected = connected;
        _ipcClient.EventReceived += OnIpcEventReceived;
    }

    public async Task InitializeAsync()
    {
        var profiles = await _profileStore.LoadAsync().ConfigureAwait(true);
        _activeProfile = profiles.FirstOrDefault() ?? new DualPlayProfile();
        SelectedLauncher = _activeProfile.LauncherKind;
        SelectedStrategy = _activeProfile.Strategy;
        EnableInterceptionForKeyboardMouse = _activeProfile.EnableInterceptionForKeyboardMouse;
        LockCursorToPrimaryMonitor = _activeProfile.LockCursorToPrimaryMonitor;
        KeepTvGameFocusedInBackground = _activeProfile.KeepTvGameFocusedInBackground;

        RefreshPrerequisiteSummary();
        RefreshDetectedGameWindows();
        await RefreshAllAsync().ConfigureAwait(true);
    }

    public void RefreshDetectedGameWindows()
    {
        var previousPid = SelectedTargetGame?.ProcessId ?? 0;
        var autoOption = new TvWindowCandidate(
            0,
            IntPtr.Zero,
            "Auto",
            "Automático (detectar no monitor da TV)",
            0,
            0);

        var currentWindows = TvGameWindowDetector.FindAllGameWindows();

        DetectedGameWindows.Clear();
        DetectedGameWindows.Add(autoOption);
        foreach (var win in currentWindows)
        {
            DetectedGameWindows.Add(win);
        }

        SelectedTargetGame = DetectedGameWindows.FirstOrDefault(w => w.ProcessId == previousPid)
                             ?? autoOption;
    }

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        RefreshPrerequisiteSummary();

        try
        {
            if (await _ipcClient.ConnectAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true))
            {
                IsServiceConnected = true;
                var snapshot = await _ipcClient.SendCommandAsync<SystemSnapshotDto>(IpcCommandNames.GetSystemSnapshot)
                    .ConfigureAwait(true);

                if (snapshot != null)
                {
                    ApplySnapshot(snapshot);
                    StatusMessage = IsSessionActive
                        ? "Sessão DualPlay ativa na TV (Ctrl+Alt+Backspace para encerrar)"
                        : "Pronto para ativar o Modo DualPlay";
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Serviço indisponível ({ex.Message}). Modo offline ativo.";
        }

        IsServiceConnected = false;
        await LoadLocalFallbackAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task StartLocalServiceAsync()
    {
        if (await _ipcClient.ConnectAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(true))
        {
            await RefreshAllAsync().ConfigureAwait(true);
            return;
        }

        var serviceExe = Path.Combine(AppContext.BaseDirectory, "DualPlay.Service.exe");
        if (!File.Exists(serviceExe))
        {
            StatusMessage = $"DualPlay.Service.exe não encontrado em {AppContext.BaseDirectory}.";
            return;
        }

        StatusMessage = "Iniciando DualPlay.Service...";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = serviceExe,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Minimized,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // Se UAC foi cancelado, inicia em modo usuário padrão para permitir testes básicos
            Process.Start(new ProcessStartInfo
            {
                FileName = serviceExe,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }

        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(500).ConfigureAwait(true);
            if (await _ipcClient.ConnectAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(true))
            {
                break;
            }
        }

        await RefreshAllAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task ToggleSessionAsync()
    {
        if (!IsServiceConnected)
        {
            await StartLocalServiceAsync().ConfigureAwait(true);
            if (!IsServiceConnected)
            {
                StatusMessage = "Serviço DualPlay não está ativo. Clique em 'Iniciar Serviço' ou 'Pré-requisitos'.";
                return;
            }
        }

        try
        {
            await SaveCurrentProfileAsync().ConfigureAwait(true);

            if (IsSessionActive)
            {
                var stopResult = await _ipcClient.SendCommandAsync<OperationResultDto>(IpcCommandNames.StopSession)
                    .ConfigureAwait(true);
                ApplySessionStatus(stopResult?.Status ?? SessionStatus.Idle());
                StatusMessage = stopResult?.Message ?? "Sessão encerrada.";
            }
            else
            {
                var startResult = await _ipcClient.SendCommandAsync<OperationResultDto>(
                    IpcCommandNames.StartSession,
                    new StartSessionRequest(_activeProfile)).ConfigureAwait(true);

                if (startResult?.Status != null)
                {
                    ApplySessionStatus(startResult.Status);
                }

                StatusMessage = startResult?.Message ?? "Sessão iniciada na TV!";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Erro na sessão: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task EmergencyStopAsync()
    {
        if (!IsServiceConnected)
        {
            return;
        }

        try
        {
            var result = await _ipcClient.SendCommandAsync<OperationResultDto>(IpcCommandNames.EmergencyStop)
                .ConfigureAwait(true);
            ApplySessionStatus(result?.Status ?? SessionStatus.Idle());
            StatusMessage = "EMERGÊNCIA: Sessão encerrada e todos os controles devolvidos.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Falha no EmergencyStop: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AssignDeviceToTvAsync(DeviceItemViewModel? item)
    {
        if (item == null || item.IsAssignedToTv)
        {
            return;
        }

        item.IsAssignedToTv = true;
        if (!TvAssignedDevices.Contains(item))
        {
            TvAssignedDevices.Add(item);
        }

        await SaveCurrentProfileAsync().ConfigureAwait(true);
        StatusMessage = $"'{item.FriendlyName}' associado à TV e salvo em profiles.json.";
    }

    [RelayCommand]
    public async Task UnassignDeviceFromTvAsync(DeviceItemViewModel? item)
    {
        if (item == null)
        {
            return;
        }

        item.IsAssignedToTv = false;
        TvAssignedDevices.Remove(item);
        await SaveCurrentProfileAsync().ConfigureAwait(true);
        StatusMessage = $"'{item.FriendlyName}' devolvido ao Monitor Principal.";
    }

    public async Task SaveCurrentProfileAsync()
    {
        _activeProfile.TargetDisplayId = SelectedTvDisplay?.Id;
        _activeProfile.TargetAudioEndpointId = SelectedAudioEndpoint?.Id;
        _activeProfile.LauncherKind = SelectedLauncher;
        _activeProfile.Strategy = SelectedStrategy;
        _activeProfile.EnableInterceptionForKeyboardMouse = EnableInterceptionForKeyboardMouse;
        _activeProfile.LockCursorToPrimaryMonitor = LockCursorToPrimaryMonitor;
        _activeProfile.KeepTvGameFocusedInBackground = KeepTvGameFocusedInBackground;
        _activeProfile.AssignedDeviceInstanceIds = TvAssignedDevices
            .Select(d => d.DeviceInstanceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        await _profileStore.SaveProfileAsync(_activeProfile).ConfigureAwait(true);

        if (IsServiceConnected)
        {
            try
            {
                await _ipcClient.SendCommandAsync<OperationResultDto>(
                    IpcCommandNames.SaveProfile,
                    new SaveProfileRequest(_activeProfile)).ConfigureAwait(true);
            }
            catch
            {
                // Mantém salvo localmente
            }
        }
    }

    private void RefreshPrerequisiteSummary()
    {
        var report = _prerequisiteChecker.CheckAll();
        PrerequisitesSummary = report.AllRequiredInstalled
            ? "Drivers obrigatórios prontos (ViGEmBus + HidHide)"
            : "Drivers pendentes — clique em 'Pré-requisitos'";
    }

    private void ApplySnapshot(SystemSnapshotDto snapshot)
    {
        ApplyDisplayList(snapshot.Displays);

        AudioEndpoints.Clear();
        foreach (var endpoint in snapshot.AudioEndpoints)
        {
            AudioEndpoints.Add(endpoint);
        }

        SelectedAudioEndpoint = AudioEndpoints.FirstOrDefault(a =>
                                    string.Equals(a.Id, _activeProfile.TargetAudioEndpointId, StringComparison.OrdinalIgnoreCase))
                                ?? AudioEndpoints.FirstOrDefault(a => a.IsHdmiOrDisplayAudio)
                                ?? AudioEndpoints.FirstOrDefault();

        RebuildDevicesList(snapshot.InputDevices);
        ApplySessionStatus(snapshot.SessionStatus);
    }

    private void ApplyDisplayList(IReadOnlyList<DisplayMonitorInfo> displays)
    {
        Displays.Clear();
        SecondaryDisplays.Clear();
        foreach (var display in displays)
        {
            Displays.Add(display);
            if (!display.IsPrimary)
            {
                SecondaryDisplays.Add(display);
            }
        }

        PrimaryDisplay = displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();
        SelectedTvDisplay = SecondaryDisplays.FirstOrDefault(d =>
                                string.Equals(d.Id, _activeProfile.TargetDisplayId, StringComparison.OrdinalIgnoreCase))
                            ?? SecondaryDisplays.FirstOrDefault();
    }

    private async Task LoadLocalFallbackAsync()
    {
        using var localDiscovery = new Win32DeviceDiscoveryService(NullLogger<Win32DeviceDiscoveryService>.Instance);
        var devices = await localDiscovery.GetConnectedDevicesAsync().ConfigureAwait(true);
        RebuildDevicesList(devices);

        var localDisplays = WinForms.Screen.AllScreens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(s => new DisplayMonitorInfo(
                s.DeviceName,
                s.DeviceName,
                s.Primary
                    ? $"Monitor Principal ({s.DeviceName})"
                    : $"Display Secundário ({s.DeviceName} • {s.Bounds.Width}x{s.Bounds.Height})",
                s.Primary,
                s.Bounds.X,
                s.Bounds.Y,
                s.Bounds.Width,
                s.Bounds.Height,
                60,
                false,
                s.Primary ? "Display Principal" : "HDMI / Display"))
            .ToList();

        if (localDisplays.Count > 0)
        {
            ApplyDisplayList(localDisplays);
        }

        StatusMessage = "Serviço DualPlay offline. Clique em 'Iniciar Serviço' ou 'Pré-requisitos'.";
    }

    private void RebuildDevicesList(IReadOnlyList<InputDeviceInfo> devices)
    {
        AvailableDevices.Clear();
        TvAssignedDevices.Clear();

        var assignedSet = new HashSet<string>(_activeProfile.AssignedDeviceInstanceIds, StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            var isAssigned = assignedSet.Contains(device.DeviceInstanceId);
            var vm = new DeviceItemViewModel(device, isAssigned);
            AvailableDevices.Add(vm);
            if (isAssigned)
            {
                TvAssignedDevices.Add(vm);
            }
        }
    }

    private void ApplySessionStatus(SessionStatus status)
    {
        IsSessionActive = status.State == SessionLifecycleState.Active;
        PrimaryActionLabel = IsSessionActive ? "Encerrar Sessão na TV" : "Ativar Modo DualPlay";
        SessionActiveChanged?.Invoke(this, IsSessionActive);
    }

    private void OnIpcEventReceived(object? sender, IpcEnvelope envelope)
    {
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            switch (envelope.Name)
            {
                case IpcEventNames.SessionStateChanged:
                    var status = envelope.DeserializePayload<SessionStatus>();
                    if (status != null)
                    {
                        ApplySessionStatus(status);
                    }
                    break;

                case IpcEventNames.DeviceConnected:
                case IpcEventNames.DeviceDisconnected:
                    _ = RefreshAllAsync();
                    break;

                case IpcEventNames.WatchdogAlert:
                    var alert = envelope.DeserializePayload<WatchdogAlertDto>();
                    if (alert != null)
                    {
                        StatusMessage = $"[Watchdog] {alert.Message}";
                    }
                    break;
            }
        });
    }

    public async Task BindGameAudioAsync(int pid)
    {
        if (!IsServiceConnected || SelectedAudioEndpoint == null || string.IsNullOrWhiteSpace(SelectedAudioEndpoint.Id))
        {
            return;
        }

        try
        {
            await _ipcClient.SendCommandAsync<OperationResultDto>(
                IpcCommandNames.BindAudioProcess,
                new BindAudioProcessRequest(pid, SelectedAudioEndpoint.Id)).ConfigureAwait(true);
        }
        catch
        {
            // Ignora falha transitória ao vincular áudio
        }
    }

    public async Task<(bool Success, string Message)> AttachFocusHookViaServiceAsync(int pid)
    {
        if (!IsServiceConnected)
        {
            return (false, "Serviço desconectado");
        }

        try
        {
            var result = await _ipcClient.SendCommandAsync<OperationResultDto>(
                IpcCommandNames.AttachFocusHook,
                new AttachFocusHookRequest(pid)).ConfigureAwait(true);

            return result != null
                ? (result.Success, result.Message)
                : (false, "Sem resposta do serviço");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task DetachAllFocusHooksViaServiceAsync()
    {
        if (!IsServiceConnected)
        {
            return;
        }

        try
        {
            await _ipcClient.SendCommandAsync<OperationResultDto>(IpcCommandNames.DetachAllFocusHooks)
                .ConfigureAwait(true);
        }
        catch
        {
            // Ignora falha transitória no detach
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _ipcClient.DisposeAsync().ConfigureAwait(false);
    }
}
