using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

/// <summary>
/// Injeta eventos de teclado e mouse isolados diretamente na janela/display da TV sem mover o cursor global.
/// </summary>
public interface ITargetInputInjector
{
    (int ScreenX, int ScreenY) VirtualCursorPosition { get; }

    void SetTarget(IntPtr targetWindowHandle, DisplayMonitorInfo targetDisplay);
    void ClearTarget();
    void InjectKey(ushort scancode, ushort state);
    void InjectMouse(ushort buttonState, ushort flags, short wheelDelta, int deltaX, int deltaY);
}
