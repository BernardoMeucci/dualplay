using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DualPlay.InputRouter.Focus;
using DualPlay.UI.Services;
using DualPlay.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DualPlay.UI.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly TrayIconService _trayService = new();
    private readonly GameFocusHookManager _focusHookManager = new(NullLogger<GameFocusHookManager>.Instance);
    private readonly DispatcherTimer _tvFocusKeeperTimer;
    private readonly HashSet<int> _audioBoundPids = new();
    private readonly HashSet<int> _serviceAttachedPids = new();
    private bool _allowRealClose;

    private static readonly string UiLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DualPlay",
        "dualplay-ui.log");

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _tvFocusKeeperTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _tvFocusKeeperTimer.Tick += async (_, _) => await ScanAndProtectTvGameAsync();

        _viewModel.SessionActiveChanged += (_, active) =>
        {
            _trayService.UpdateStatusText(active);
            SyncTvFocusKeeper();
        };
        _viewModel.TargetGameConfigChanged += (_, _) => SyncTvFocusKeeper();

        _hotkeyService.EmergencyHotkeyPressed += async (_, _) =>
        {
            await StopTvFocusKeeperAsync();
            await _viewModel.EmergencyStopAsync();
        };

        _trayService.OpenRequested += (_, _) =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        };
        _trayService.EmergencyStopRequested += async (_, _) =>
        {
            await StopTvFocusKeeperAsync();
            await _viewModel.EmergencyStopAsync();
        };
        _trayService.ExitRequested += async (_, _) =>
        {
            _allowRealClose = true;
            await StopTvFocusKeeperAsync();
            await _viewModel.EmergencyStopAsync();
            Close();
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void SyncTvFocusKeeper()
    {
        if (_viewModel.IsSessionActive &&
            _viewModel.KeepTvGameFocusedInBackground &&
            (_viewModel.SelectedTvDisplay != null || _viewModel.SelectedTargetGame?.ProcessId > 0))
        {
            if (!_tvFocusKeeperTimer.IsEnabled)
            {
                _tvFocusKeeperTimer.Start();
            }

            _ = ScanAndProtectTvGameAsync();
        }
        else
        {
            _ = StopTvFocusKeeperAsync();
        }
    }

    private async Task StopTvFocusKeeperAsync()
    {
        _tvFocusKeeperTimer.Stop();
        _focusHookManager.DetachAll();
        _audioBoundPids.Clear();
        _serviceAttachedPids.Clear();
        _viewModel.IsFocusKeeperAttached = false;
        _viewModel.DetectedTvGameLabel = "Nenhum jogo detectado na TV";
        await _viewModel.DetachAllFocusHooksViaServiceAsync();
    }

    private async Task ScanAndProtectTvGameAsync()
    {
        _viewModel.RefreshDetectedGameWindows();

        if (!_viewModel.IsSessionActive || !_viewModel.KeepTvGameFocusedInBackground)
        {
            return;
        }

        IReadOnlyList<TvWindowCandidate> candidates;
        if (_viewModel.SelectedTargetGame is { ProcessId: > 0 } manualTarget)
        {
            candidates = new[] { manualTarget };
        }
        else if (_viewModel.SelectedTvDisplay != null)
        {
            candidates = TvGameWindowDetector.FindWindowsOnDisplay(_viewModel.SelectedTvDisplay);
        }
        else
        {
            return;
        }

        if (candidates.Count == 0)
        {
            _viewModel.IsFocusKeeperAttached = false;
            _viewModel.DetectedTvGameLabel =
                $"Aguardando jogo em {_viewModel.SelectedTvDisplay?.DeviceName ?? "TV"} (ou selecione em Jogo Alvo)...";
            return;
        }

        var activePids = candidates.Select(c => c.ProcessId).ToHashSet();
        _audioBoundPids.RemoveWhere(pid => !activePids.Contains(pid));
        _serviceAttachedPids.RemoveWhere(pid => !activePids.Contains(pid));

        var hookDllPath = Path.Combine(AppContext.BaseDirectory, "DualPlay.FocusHook.dll");
        var topGame = candidates[0];
        string? topFailureMessage = null;

        foreach (var candidate in candidates)
        {
            var isAlreadyAttached = _serviceAttachedPids.Contains(candidate.ProcessId) ||
                                    _focusHookManager.IsAttached(candidate.ProcessId);

            if (!isAlreadyAttached)
            {
                var (serviceOk, serviceMsg) = await _viewModel.AttachFocusHookViaServiceAsync(candidate.ProcessId);
                if (serviceOk)
                {
                    _serviceAttachedPids.Add(candidate.ProcessId);
                    WriteDiagLog($"Attach(Service) PID={candidate.ProcessId} ({candidate.ProcessName}, Mon={candidate.MonitorDeviceName}) -> True: {serviceMsg}");
                }
                else
                {
                    var localResult = _focusHookManager.AttachToProcess(candidate.ProcessId, hookDllPath);
                    WriteDiagLog($"Attach(Local) PID={candidate.ProcessId} ({candidate.ProcessName}, Mon={candidate.MonitorDeviceName}) -> {localResult.Attached}: {localResult.Message} [Service: {serviceMsg}]");
                    if (!localResult.Attached && candidate.ProcessId == topGame.ProcessId)
                    {
                        topFailureMessage = localResult.Message;
                    }
                }
            }

            if (_audioBoundPids.Add(candidate.ProcessId))
            {
                await _viewModel.BindGameAudioAsync(candidate.ProcessId);
            }
        }

        var topAttached = _serviceAttachedPids.Contains(topGame.ProcessId) ||
                          _focusHookManager.IsAttached(topGame.ProcessId);

        if (topAttached)
        {
            _viewModel.IsFocusKeeperAttached = true;
            _viewModel.DetectedTvGameLabel = $"Focus Keeper ON (Inline): {topGame.WindowTitle} (PID {topGame.ProcessId})";
        }
        else if (!string.IsNullOrWhiteSpace(topFailureMessage))
        {
            _viewModel.IsFocusKeeperAttached = false;
            var hint = topFailureMessage.Contains("erro Win32 5", StringComparison.OrdinalIgnoreCase)
                ? " — Execute o DualPlay.UI como Administrador"
                : string.Empty;
            _viewModel.DetectedTvGameLabel = $"Janela na TV: {topGame.WindowTitle} ({topFailureMessage}{hint})";
        }
    }

    private static void WriteDiagLog(string line)
    {
        try
        {
            var dir = Path.GetDirectoryName(UiLogPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(UiLogPath, $"[{DateTimeOffset.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        }
        catch
        {
            // Ignora falha de log
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hotkeyService.Attach(this);
        await _viewModel.InitializeAsync();
        SyncTvFocusKeeper();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        await StopTvFocusKeeperAsync();
        _focusHookManager.Dispose();
        _hotkeyService.Dispose();
        _trayService.Dispose();
        await _viewModel.DisposeAsync();
    }

    private async void OnDeviceAssignRequested(object? sender, DeviceItemViewModel vm)
    {
        await _viewModel.AssignDeviceToTvAsync(vm);
    }

    private async void OnTvDeviceDropped(object? sender, DeviceItemViewModel vm)
    {
        await _viewModel.AssignDeviceToTvAsync(vm);
    }

    private async void OnTvDeviceRemoved(object? sender, DeviceItemViewModel vm)
    {
        await _viewModel.UnassignDeviceFromTvAsync(vm);
    }

    private void OnOpenSetupClicked(object sender, RoutedEventArgs e)
    {
        var wizard = new SetupWizardWindow { Owner = this };
        wizard.ShowDialog();
        _ = _viewModel.InitializeAsync();
    }
}
