using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.Service.Interop;

namespace DualPlay.Service.Display;

/// <summary>
/// Descobre monitores conectados (físicos e virtuais) com resolução, taxa de atualização e coordenadas.
/// </summary>
public sealed class Win32DisplayDiscovery : IDisplayDiscovery
{
    public Task<IReadOnlyList<DisplayMonitorInfo>> GetDisplaysAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var adapterMap = ReadDisplayAdapters();
        var monitors = new List<DisplayMonitorInfo>();

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
                };

                if (!NativeMethods.GetMonitorInfo(hMonitor, ref info))
                {
                    return true;
                }

                var devMode = new NativeMethods.DEVMODE
                {
                    dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>()
                };

                var hasMode = NativeMethods.EnumDisplaySettings(
                    info.szDevice,
                    NativeMethods.ENUM_CURRENT_SETTINGS,
                    ref devMode);

                var width = hasMode && devMode.dmPelsWidth > 0
                    ? devMode.dmPelsWidth
                    : info.rcMonitor.Right - info.rcMonitor.Left;
                var height = hasMode && devMode.dmPelsHeight > 0
                    ? devMode.dmPelsHeight
                    : info.rcMonitor.Bottom - info.rcMonitor.Top;
                var hz = hasMode && devMode.dmDisplayFrequency > 0
                    ? devMode.dmDisplayFrequency
                    : 60;

                var isPrimary = (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0;
                adapterMap.TryGetValue(info.szDevice, out var adapterInfo);

                var friendly = !string.IsNullOrWhiteSpace(adapterInfo.MonitorName)
                    ? adapterInfo.MonitorName
                    : isPrimary ? "Monitor Principal" : $"Monitor Secundário ({info.szDevice})";

                var isVirtual = friendly.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                                || friendly.Contains("Idd", StringComparison.OrdinalIgnoreCase)
                                || friendly.Contains("SudoVDA", StringComparison.OrdinalIgnoreCase);

                var connectionType = friendly.Contains("HDMI", StringComparison.OrdinalIgnoreCase) || !isPrimary
                    ? "HDMI / Display"
                    : "Display Principal";

                monitors.Add(new DisplayMonitorInfo(
                    info.szDevice,
                    info.szDevice,
                    friendly,
                    isPrimary,
                    info.rcMonitor.Left,
                    info.rcMonitor.Top,
                    width,
                    height,
                    hz,
                    isVirtual,
                    connectionType));

                return true;
            },
            IntPtr.Zero);

        var ordered = monitors
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult<IReadOnlyList<DisplayMonitorInfo>>(ordered);
    }

    private static Dictionary<string, (string AdapterString, string MonitorName)> ReadDisplayAdapters()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var adapter = new NativeMethods.DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };

        for (uint i = 0; NativeMethods.EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            if ((adapter.StateFlags & NativeMethods.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0 ||
                (adapter.StateFlags & NativeMethods.DISPLAY_DEVICE_MIRRORING_DRIVER) != 0)
            {
                continue;
            }

            var monitor = new NativeMethods.DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
            var monitorName = adapter.DeviceString;
            if (NativeMethods.EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 0) &&
                !string.IsNullOrWhiteSpace(monitor.DeviceString))
            {
                monitorName = monitor.DeviceString;
            }

            map[adapter.DeviceName] = (adapter.DeviceString, monitorName);
        }

        return map;
    }
}
