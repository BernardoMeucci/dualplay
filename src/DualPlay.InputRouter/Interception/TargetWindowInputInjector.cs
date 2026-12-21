using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.InputRouter.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.InputRouter.Interception;

/// <summary>
/// Mantém um cursor virtual confinado exclusivamente ao monitor da TV e envia teclado/mouse via PostMessage
/// para a janela da sessão secundária sem interferir no foco ou cursor do monitor principal.
/// </summary>
public sealed class TargetWindowInputInjector : ITargetInputInjector
{
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint MAPVK_VSC_TO_VK_EX = 3;

    private const ushort INTERCEPTION_MOUSE_LEFT_BUTTON_DOWN = 0x001;
    private const ushort INTERCEPTION_MOUSE_LEFT_BUTTON_UP = 0x002;
    private const ushort INTERCEPTION_MOUSE_RIGHT_BUTTON_DOWN = 0x004;
    private const ushort INTERCEPTION_MOUSE_RIGHT_BUTTON_UP = 0x008;
    private const ushort INTERCEPTION_MOUSE_MIDDLE_BUTTON_DOWN = 0x010;
    private const ushort INTERCEPTION_MOUSE_MIDDLE_BUTTON_UP = 0x020;
    private const ushort INTERCEPTION_MOUSE_WHEEL = 0x400;
    private const ushort INTERCEPTION_MOUSE_MOVE_ABSOLUTE = 0x001;

    private readonly ILogger<TargetWindowInputInjector> _logger;
    private readonly object _sync = new();
    private IntPtr _targetHwnd;
    private DisplayMonitorInfo? _targetDisplay;
    private int _cursorX;
    private int _cursorY;

    public TargetWindowInputInjector(ILogger<TargetWindowInputInjector> logger)
    {
        _logger = logger;
    }

    public (int ScreenX, int ScreenY) VirtualCursorPosition
    {
        get
        {
            lock (_sync)
            {
                return (_cursorX, _cursorY);
            }
        }
    }

    public void SetTarget(IntPtr targetWindowHandle, DisplayMonitorInfo targetDisplay)
    {
        ArgumentNullException.ThrowIfNull(targetDisplay);

        lock (_sync)
        {
            _targetHwnd = targetWindowHandle;
            _targetDisplay = targetDisplay;
            _cursorX = targetDisplay.X + Math.Max(1, targetDisplay.Width) / 2;
            _cursorY = targetDisplay.Y + Math.Max(1, targetDisplay.Height) / 2;
        }
    }

    public void ClearTarget()
    {
        lock (_sync)
        {
            _targetHwnd = IntPtr.Zero;
            _targetDisplay = null;
            _cursorX = 0;
            _cursorY = 0;
        }
    }

    public void InjectKey(ushort scancode, ushort state)
    {
        IntPtr hwnd;
        lock (_sync)
        {
            hwnd = _targetHwnd;
        }

        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var isKeyUp = (state & InterceptionNative.KEY_UP_FLAG) != 0;
        var vk = MapVirtualKey(scancode, MAPVK_VSC_TO_VK_EX);
        if (vk == 0)
        {
            return;
        }

        var lParam = ((IntPtr)((scancode & 0xFF) << 16 | 1));
        if (isKeyUp)
        {
            lParam = (IntPtr)((long)lParam | 0xC0000000L);
        }

        PostMessage(hwnd, isKeyUp ? WM_KEYUP : WM_KEYDOWN, (IntPtr)vk, lParam);
    }

    public void InjectMouse(ushort buttonState, ushort flags, short wheelDelta, int deltaX, int deltaY)
    {
        IntPtr hwnd;
        int screenX;
        int screenY;

        lock (_sync)
        {
            if (_targetDisplay == null)
            {
                return;
            }

            int nextX;
            int nextY;
            if ((flags & INTERCEPTION_MOUSE_MOVE_ABSOLUTE) != 0)
            {
                nextX = _targetDisplay.X + deltaX * Math.Max(1, _targetDisplay.Width) / 65535;
                nextY = _targetDisplay.Y + deltaY * Math.Max(1, _targetDisplay.Height) / 65535;
            }
            else
            {
                nextX = _cursorX + deltaX;
                nextY = _cursorY + deltaY;
            }

            (_cursorX, _cursorY) = ClampCursorToDisplay(nextX, nextY, _targetDisplay);
            screenX = _cursorX;
            screenY = _cursorY;
            hwnd = _targetHwnd;
        }

        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var pt = new POINT { X = screenX, Y = screenY };
        if (!ScreenToClient(hwnd, ref pt))
        {
            _logger.LogTrace("ScreenToClient falhou para HWND 0x{Hwnd:X}.", hwnd.ToInt64());
            return;
        }

        var lParam = MakeLParam(pt.X, pt.Y);
        PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);

        if ((buttonState & INTERCEPTION_MOUSE_LEFT_BUTTON_DOWN) != 0)
        {
            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)1, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_LEFT_BUTTON_UP) != 0)
        {
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_RIGHT_BUTTON_DOWN) != 0)
        {
            PostMessage(hwnd, WM_RBUTTONDOWN, (IntPtr)2, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_RIGHT_BUTTON_UP) != 0)
        {
            PostMessage(hwnd, WM_RBUTTONUP, IntPtr.Zero, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_MIDDLE_BUTTON_DOWN) != 0)
        {
            PostMessage(hwnd, WM_MBUTTONDOWN, (IntPtr)16, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_MIDDLE_BUTTON_UP) != 0)
        {
            PostMessage(hwnd, WM_MBUTTONUP, IntPtr.Zero, lParam);
        }
        if ((buttonState & INTERCEPTION_MOUSE_WHEEL) != 0 && wheelDelta != 0)
        {
            var wParam = (IntPtr)((wheelDelta << 16) & unchecked((int)0xFFFF0000));
            PostMessage(hwnd, WM_MOUSEWHEEL, wParam, MakeLParam(screenX, screenY));
        }
    }

    public static (int X, int Y) ClampCursorToDisplay(int x, int y, DisplayMonitorInfo display)
    {
        ArgumentNullException.ThrowIfNull(display);
        var maxX = display.X + Math.Max(1, display.Width) - 1;
        var maxY = display.Y + Math.Max(1, display.Height) - 1;
        return (Math.Clamp(x, display.X, maxX), Math.Clamp(y, display.Y, maxY));
    }

    private static IntPtr MakeLParam(int x, int y) => (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);
}
