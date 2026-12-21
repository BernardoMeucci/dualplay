using System.Diagnostics;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.Service.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.Service.Session;

/// <summary>
/// Estratégia de isolamento usando janela/host dedicado posicionado no monitor da TV (com suporte a Virtual Display WDDM),
/// mantendo aceleração de GPU nativa (DX11/DX12/Vulkan) sem encoding de CPU e retornando o HWND alvo para injeção.
/// </summary>
public sealed class VirtualDisplaySessionStrategy : ISessionHostStrategy
{
    private readonly ILogger<VirtualDisplaySessionStrategy> _logger;

    public VirtualDisplaySessionStrategy(ILogger<VirtualDisplaySessionStrategy> logger)
    {
        _logger = logger;
    }

    public SessionStrategyKind Kind => SessionStrategyKind.VirtualDisplayHost;

    public bool IsSupported() => OperatingSystem.IsWindows();

    public async Task<SessionLaunchResult> StartAsync(
        DualPlayProfile profile,
        DisplayMonitorInfo targetDisplay,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var trackedPids = new List<int>();
        var targetHwnd = IntPtr.Zero;

        if (profile.AutoStartLauncher && profile.LauncherKind != TvLauncherKind.None)
        {
            var startInfo = BuildLauncherStartInfo(profile);
            if (startInfo != null)
            {
                try
                {
                    var process = Process.Start(startInfo);
                    if (process != null)
                    {
                        trackedPids.Add(process.Id);
                        targetHwnd = await TryMoveMainWindowToDisplayAsync(process, targetDisplay, ct)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Não foi possível iniciar o launcher {Launcher} automaticamente.", profile.LauncherKind);
                }
            }
        }

        return new SessionLaunchResult(
            WindowsSessionId: null,
            TrackedProcessIds: trackedPids,
            Description: $"VirtualDisplayHost ativo em {targetDisplay.FriendlyName} ({targetDisplay.ResolutionLabel})",
            TargetWindowHandle: targetHwnd);
    }

    public Task StopAsync(SessionLaunchResult? activeLaunch, CancellationToken ct = default)
    {
        if (activeLaunch == null)
        {
            return Task.CompletedTask;
        }

        foreach (var pid in activeLaunch.TrackedProcessIds)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                {
                    proc.CloseMainWindow();
                    if (!proc.WaitForExit(1500))
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Processo {Pid} já encerrado durante StopAsync.", pid);
            }
        }

        return Task.CompletedTask;
    }

    private static ProcessStartInfo? BuildLauncherStartInfo(DualPlayProfile profile)
    {
        return profile.LauncherKind switch
        {
            TvLauncherKind.SteamBigPicture => new ProcessStartInfo
            {
                FileName = "steam://open/bigpicture",
                UseShellExecute = true
            },
            TvLauncherKind.PlayniteFullscreen => new ProcessStartInfo
            {
                FileName = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Playnite",
                    "Playnite.FullscreenApp.exe"),
                UseShellExecute = true
            },
            TvLauncherKind.CustomExecutable when !string.IsNullOrWhiteSpace(profile.CustomLauncherPath) => new ProcessStartInfo
            {
                FileName = profile.CustomLauncherPath,
                UseShellExecute = true
            },
            _ => null
        };
    }

    private static async Task<IntPtr> TryMoveMainWindowToDisplayAsync(
        Process process,
        DisplayMonitorInfo display,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10 && !ct.IsCancellationRequested; attempt++)
        {
            await Task.Delay(300, ct).ConfigureAwait(false);
            process.Refresh();
            if (process.HasExited)
            {
                return IntPtr.Zero;
            }

            if (process.MainWindowHandle != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    process.MainWindowHandle,
                    IntPtr.Zero,
                    display.X,
                    display.Y,
                    display.Width,
                    display.Height,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                return process.MainWindowHandle;
            }
        }

        return IntPtr.Zero;
    }
}
