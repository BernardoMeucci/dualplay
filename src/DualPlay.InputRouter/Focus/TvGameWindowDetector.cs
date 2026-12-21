using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DualPlay.Core.Models;

namespace DualPlay.InputRouter.Focus;

public sealed record TvWindowCandidate(
    int ProcessId,
    IntPtr WindowHandle,
    string ProcessName,
    string WindowTitle,
    int Width,
    int Height,
    string MonitorDeviceName = "");

/// <summary>
/// Detecta janelas de jogos ou emuladores visíveis no display da TV usando MonitorFromWindow (imune a escala DPI),
/// ignorando processos do sistema e do DualPlay.
/// </summary>
public static class TvGameWindowDetector
{
    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "dwm",
        "ShellExperienceHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "TextInputHost",
        "ApplicationFrameHost",
        "DualPlay.UI",
        "DualPlay.Service",
        "DualPlay.Setup",
        "Taskmgr",
        "SystemSettings",
        "svchost",
        "csrss"
    };

    private static readonly HashSet<string> AutoExcludedNonGameNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "discord",
        "spotify",
        "Code",
        "devenv",
        "WindowsTerminal",
        "cmd",
        "powershell",
        "pwsh",
        "notepad"
    };

    public static bool IsExcludedProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return true;
        }

        var normalized = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        return ExcludedProcessNames.Contains(normalized);
    }

    public static bool IsAutoExcludedNonGameProcess(string? processName)
    {
        if (IsExcludedProcess(processName))
        {
            return true;
        }

        var normalized = processName!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        return AutoExcludedNonGameNames.Contains(normalized);
    }

    public static bool IsWindowCenterInsideDisplay(
        int left,
        int top,
        int right,
        int bottom,
        DisplayMonitorInfo display)
    {
        ArgumentNullException.ThrowIfNull(display);

        var width = right - left;
        var height = bottom - top;
        if (width < 200 || height < 150)
        {
            return false;
        }

        var centerX = left + width / 2;
        var centerY = top + height / 2;

        return centerX >= display.X &&
               centerX < display.X + Math.Max(1, display.Width) &&
               centerY >= display.Y &&
               centerY < display.Y + Math.Max(1, display.Height);
    }

    public static bool MatchesDisplay(
        string? windowMonitorDeviceName,
        int left,
        int top,
        int right,
        int bottom,
        DisplayMonitorInfo display)
    {
        ArgumentNullException.ThrowIfNull(display);

        if (right - left < 200 || bottom - top < 150)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(windowMonitorDeviceName))
        {
            return string.Equals(windowMonitorDeviceName, display.DeviceName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(windowMonitorDeviceName, display.Id, StringComparison.OrdinalIgnoreCase);
        }

        return IsWindowCenterInsideDisplay(left, top, right, bottom, display);
    }

    public static IReadOnlyList<TvWindowCandidate> FindWindowsOnDisplay(DisplayMonitorInfo tvDisplay)
    {
        ArgumentNullException.ThrowIfNull(tvDisplay);
        return EnumerateCandidateWindows(tvDisplay);
    }

    public static IReadOnlyList<TvWindowCandidate> FindAllGameWindows()
    {
        return EnumerateCandidateWindows(filterByDisplay: null);
    }

    private static IReadOnlyList<TvWindowCandidate> EnumerateCandidateWindows(DisplayMonitorInfo? filterByDisplay)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<TvWindowCandidate>();
        }

        var candidates = new List<TvWindowCandidate>();
        var selfPid = Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            var exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0)
            {
                return true;
            }

            var owner = GetWindow(hWnd, GW_OWNER);
            if (owner != IntPtr.Zero && IsWindowVisible(owner))
            {
                return true;
            }

            if (!GetWindowRect(hWnd, out var rect))
            {
                return true;
            }

            if (rect.Right - rect.Left < 200 || rect.Bottom - rect.Top < 150)
            {
                return true;
            }

            var monitorDevice = GetMonitorDeviceName(hWnd);
            if (filterByDisplay != null &&
                !MatchesDisplay(monitorDevice, rect.Left, rect.Top, rect.Right, rect.Bottom, filterByDisplay))
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0 || pid == selfPid)
            {
                return true;
            }

            try
            {
                using var proc = Process.GetProcessById((int)pid);
                var isExcluded = filterByDisplay != null
                    ? IsAutoExcludedNonGameProcess(proc.ProcessName)
                    : IsExcludedProcess(proc.ProcessName);
                if (isExcluded)
                {
                    return true;
                }

                var title = ReadWindowTitle(hWnd);
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = proc.ProcessName;
                }

                candidates.Add(new TvWindowCandidate(
                    (int)pid,
                    hWnd,
                    proc.ProcessName,
                    title,
                    rect.Right - rect.Left,
                    rect.Bottom - rect.Top,
                    monitorDevice));
            }
            catch
            {
                // Processo protegido ou já encerrado
            }

            return true;
        }, IntPtr.Zero);

        return candidates
            .OrderByDescending(c => (long)c.Width * c.Height)
            .ToList();
    }

    private static string GetMonitorDeviceName(IntPtr hWnd)
    {
        var hMonitor = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
        if (hMonitor == IntPtr.Zero)
        {
            return string.Empty;
        }

        var mi = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(hMonitor, ref mi) ? mi.szDevice : string.Empty;
    }

    private static string ReadWindowTitle(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        var len = GetWindowText(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);
}
