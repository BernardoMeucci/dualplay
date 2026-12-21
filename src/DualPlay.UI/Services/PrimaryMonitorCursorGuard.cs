using System.Runtime.InteropServices;
using System.Windows.Threading;
using DualPlay.Core.Models;

namespace DualPlay.UI.Services;

/// <summary>
/// Protege o cursor do mouse no Monitor Principal enquanto uma sessão DualPlay está ativa na TV,
/// usando ClipCursor + hook WH_MOUSE_LL + resgate contínuo caso um jogo em tela cheia puxe o cursor para o Monitor 2.
/// </summary>
public sealed class PrimaryMonitorCursorGuard : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEMOVE = 0x0200;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClipCursor(ref RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClipCursor(IntPtr lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClipCursor(out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly DispatcherTimer _watchdogTimer;
    private LowLevelMouseProc? _hookDelegate;
    private IntPtr _hookHandle = IntPtr.Zero;
    private DisplayMonitorInfo? _primaryDisplay;
    private DisplayMonitorInfo? _tvDisplay;
    private RECT _primaryRect;
    private int _lastValidX;
    private int _lastValidY;
    private bool _disposed;

    public bool IsActive { get; private set; }

    public PrimaryMonitorCursorGuard()
    {
        _watchdogTimer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _watchdogTimer.Tick += (_, _) => EnforceClipAndRescue();
    }

    public static bool IsPointInsideDisplay(int x, int y, DisplayMonitorInfo display)
    {
        ArgumentNullException.ThrowIfNull(display);
        return x >= display.X &&
               x < display.X + Math.Max(1, display.Width) &&
               y >= display.Y &&
               y < display.Y + Math.Max(1, display.Height);
    }

    public static (int X, int Y) ClampPointToDisplay(int x, int y, DisplayMonitorInfo display)
    {
        ArgumentNullException.ThrowIfNull(display);
        var maxX = display.X + Math.Max(1, display.Width) - 1;
        var maxY = display.Y + Math.Max(1, display.Height) - 1;
        return (Math.Clamp(x, display.X, maxX), Math.Clamp(y, display.Y, maxY));
    }

    public static bool ShouldRescueCursor(int x, int y, DisplayMonitorInfo primaryDisplay, DisplayMonitorInfo? tvDisplay)
    {
        ArgumentNullException.ThrowIfNull(primaryDisplay);
        if (tvDisplay != null && IsPointInsideDisplay(x, y, tvDisplay))
        {
            return true;
        }

        return !IsPointInsideDisplay(x, y, primaryDisplay);
    }

    public void Start(DisplayMonitorInfo primaryDisplay, DisplayMonitorInfo? tvDisplay)
    {
        ArgumentNullException.ThrowIfNull(primaryDisplay);
        if (_disposed)
        {
            return;
        }

        Stop();

        _primaryDisplay = primaryDisplay;
        _tvDisplay = tvDisplay;
        _primaryRect = new RECT
        {
            Left = primaryDisplay.X,
            Top = primaryDisplay.Y,
            Right = primaryDisplay.X + Math.Max(1, primaryDisplay.Width),
            Bottom = primaryDisplay.Y + Math.Max(1, primaryDisplay.Height)
        };

        if (GetCursorPos(out var pt) && !ShouldRescueCursor(pt.X, pt.Y, primaryDisplay, tvDisplay))
        {
            _lastValidX = pt.X;
            _lastValidY = pt.Y;
        }
        else
        {
            _lastValidX = primaryDisplay.X + Math.Max(1, primaryDisplay.Width) / 2;
            _lastValidY = primaryDisplay.Y + Math.Max(1, primaryDisplay.Height) / 2;
            SetCursorPos(_lastValidX, _lastValidY);
        }

        ClipCursor(ref _primaryRect);

        _hookDelegate = HookCallback;
        var moduleHandle = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookDelegate, moduleHandle, 0);

        IsActive = true;
        _watchdogTimer.Start();
    }

    public void Stop()
    {
        _watchdogTimer.Stop();

        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        _hookDelegate = null;

        if (IsActive)
        {
            ClipCursor(IntPtr.Zero);
            IsActive = false;
        }

        _primaryDisplay = null;
        _tvDisplay = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)WM_MOUSEMOVE && _primaryDisplay != null)
        {
            var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (ShouldRescueCursor(hookStruct.pt.X, hookStruct.pt.Y, _primaryDisplay, _tvDisplay))
            {
                var (clampedX, clampedY) = ClampPointToDisplay(hookStruct.pt.X, hookStruct.pt.Y, _primaryDisplay);
                _lastValidX = clampedX;
                _lastValidY = clampedY;
                SetCursorPos(clampedX, clampedY);
                return (IntPtr)1;
            }

            _lastValidX = hookStruct.pt.X;
            _lastValidY = hookStruct.pt.Y;
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void EnforceClipAndRescue()
    {
        if (!IsActive || _primaryDisplay == null)
        {
            return;
        }

        if (GetClipCursor(out var currentClip))
        {
            if (currentClip.Left != _primaryRect.Left ||
                currentClip.Top != _primaryRect.Top ||
                currentClip.Right != _primaryRect.Right ||
                currentClip.Bottom != _primaryRect.Bottom)
            {
                ClipCursor(ref _primaryRect);
            }
        }

        if (GetCursorPos(out var currentPos) &&
            ShouldRescueCursor(currentPos.X, currentPos.Y, _primaryDisplay, _tvDisplay))
        {
            var (targetX, targetY) = ClampPointToDisplay(_lastValidX, _lastValidY, _primaryDisplay);
            SetCursorPos(targetX, targetY);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
