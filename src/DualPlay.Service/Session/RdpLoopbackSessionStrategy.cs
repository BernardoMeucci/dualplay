using System.Diagnostics;
using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.Service.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DualPlay.Service.Session;

/// <summary>
/// Estratégia opcional baseada em RDP Loopback (127.0.0.2) com login automático via cmdkey,
/// aceleração de GPU habilitada via política e rastreamento real da sessão/PIDs via WTS API.
/// </summary>
public sealed class RdpLoopbackSessionStrategy : ISessionHostStrategy
{
    private readonly HiddenLocalUserManager _userManager;
    private readonly ILogger<RdpLoopbackSessionStrategy> _logger;
    private string? _lastRdpFilePath;

    public RdpLoopbackSessionStrategy(
        HiddenLocalUserManager userManager,
        ILogger<RdpLoopbackSessionStrategy> logger)
    {
        _userManager = userManager;
        _logger = logger;
    }

    public SessionStrategyKind Kind => SessionStrategyKind.RdpLoopback;

    public bool IsSupported()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var mstscPath = Path.Combine(Environment.SystemDirectory, "mstsc.exe");
        return File.Exists(mstscPath);
    }

    public async Task<SessionLaunchResult> StartAsync(
        DualPlayProfile profile,
        DisplayMonitorInfo targetDisplay,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        EnsureGpuHardwarePolicies();
        var creds = _userManager.EnsureHiddenUserWithCredentials();
        _userManager.StoreRdpLoopbackCredential(creds.Username, creds.Password);

        var rdpFile = Path.Combine(Path.GetTempPath(), $"dualplay_{Guid.NewGuid():N}.rdp");
        var rdpContent = string.Join(Environment.NewLine,
            "full address:s:127.0.0.2",
            $"username:s:{creds.Username}",
            $"desktopwidth:i:{targetDisplay.Width}",
            $"desktopheight:i:{targetDisplay.Height}",
            $"winposstr:s:0,3,{targetDisplay.X},{targetDisplay.Y},{targetDisplay.X + targetDisplay.Width},{targetDisplay.Y + targetDisplay.Height}",
            "screen mode id:i:2",
            "audiomode:i:0",
            "redirectclipboard:i:0",
            "prompt for credentials:i:0",
            "use multimon:i:0");

        await File.WriteAllTextAsync(rdpFile, rdpContent, ct).ConfigureAwait(false);
        _lastRdpFilePath = rdpFile;

        var mstsc = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "mstsc.exe"),
            Arguments = $"\"{rdpFile}\"",
            UseShellExecute = false
        });

        var pids = new List<int>();
        var targetHwnd = IntPtr.Zero;
        if (mstsc != null)
        {
            pids.Add(mstsc.Id);
            targetHwnd = await WaitForMainWindowAsync(mstsc, ct).ConfigureAwait(false);
        }

        var sessionId = await WaitForUserSessionIdAsync(creds.Username, ct).ConfigureAwait(false);
        if (sessionId.HasValue)
        {
            pids.AddRange(EnumerateSessionProcessIds(sessionId.Value));
        }

        return new SessionLaunchResult(
            sessionId,
            pids.Distinct().ToList(),
            $"RDP Loopback (127.0.0.2) iniciado para {creds.Username} em {targetDisplay.FriendlyName}",
            targetHwnd);
    }

    public Task StopAsync(SessionLaunchResult? activeLaunch, CancellationToken ct = default)
    {
        if (activeLaunch != null)
        {
            if (activeLaunch.WindowsSessionId is > 0)
            {
                NativeMethods.WTSLogoffSession(IntPtr.Zero, activeLaunch.WindowsSessionId.Value, bWait: false);
            }

            foreach (var pid in activeLaunch.TrackedProcessIds)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Processo já encerrado
                }
            }
        }

        _userManager.RemoveRdpLoopbackCredential();
        if (!string.IsNullOrWhiteSpace(_lastRdpFilePath) && File.Exists(_lastRdpFilePath))
        {
            try { File.Delete(_lastRdpFilePath); } catch { }
            _lastRdpFilePath = null;
        }

        return Task.CompletedTask;
    }

    private void EnsureGpuHardwarePolicies()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services",
                writable: true);
            key?.SetValue("bEnumerateHWBeforeSW", 1, RegistryValueKind.DWord);
            key?.SetValue("UseHardwareGraphicsAdapters", 1, RegistryValueKind.DWord);
            key?.SetValue("AVC444ModePreferred", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível aplicar políticas de GPU RDP (requer elevação SYSTEM/Admin).");
        }
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(Process process, CancellationToken ct)
    {
        for (var i = 0; i < 10 && !ct.IsCancellationRequested; i++)
        {
            await Task.Delay(200, ct).ConfigureAwait(false);
            process.Refresh();
            if (process.HasExited)
            {
                return IntPtr.Zero;
            }

            if (process.MainWindowHandle != IntPtr.Zero)
            {
                return process.MainWindowHandle;
            }
        }

        return IntPtr.Zero;
    }

    private static async Task<int?> WaitForUserSessionIdAsync(string username, CancellationToken ct)
    {
        for (var i = 0; i < 6 && !ct.IsCancellationRequested; i++)
        {
            var id = FindUserSessionId(username);
            if (id.HasValue)
            {
                return id;
            }

            await Task.Delay(300, ct).ConfigureAwait(false);
        }

        return null;
    }

    private static int? FindUserSessionId(string username)
    {
        if (!NativeMethods.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var ppSessionInfo, out var count))
        {
            return null;
        }

        try
        {
            var size = Marshal.SizeOf<NativeMethods.WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.WTS_SESSION_INFO>(ppSessionInfo + i * size);
                if (info.SessionID <= 0 || info.State != NativeMethods.WTS_CONNECTSTATE_CLASS.WTSActive)
                {
                    continue;
                }

                if (NativeMethods.WTSQuerySessionInformation(
                        IntPtr.Zero,
                        info.SessionID,
                        NativeMethods.WTS_INFO_CLASS.WTSUserName,
                        out var userBuf,
                        out _))
                {
                    try
                    {
                        var sessionUser = Marshal.PtrToStringUni(userBuf);
                        if (string.Equals(sessionUser, username, StringComparison.OrdinalIgnoreCase))
                        {
                            return info.SessionID;
                        }
                    }
                    finally
                    {
                        NativeMethods.WTSFreeMemory(userBuf);
                    }
                }
            }
        }
        finally
        {
            NativeMethods.WTSFreeMemory(ppSessionInfo);
        }

        return null;
    }

    private static IReadOnlyList<int> EnumerateSessionProcessIds(int sessionId)
    {
        var pids = new List<int>();
        if (!NativeMethods.WTSEnumerateProcesses(IntPtr.Zero, 0, 1, out var ppProcessInfo, out var count))
        {
            return pids;
        }

        try
        {
            var size = Marshal.SizeOf<NativeMethods.WTS_PROCESS_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.WTS_PROCESS_INFO>(ppProcessInfo + i * size);
                if (info.SessionId == sessionId && info.ProcessId > 0)
                {
                    pids.Add(info.ProcessId);
                }
            }
        }
        finally
        {
            NativeMethods.WTSFreeMemory(ppProcessInfo);
        }

        return pids;
    }
}
