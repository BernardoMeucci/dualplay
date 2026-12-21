using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

/// <summary>
/// Abstração para leitura contínua de gamepads físicos (XInput) e envio de vibração.
/// </summary>
public interface IPhysicalGamepadReader
{
    IReadOnlyList<int> GetConnectedUserIndices();
    bool TryReadState(int userIndex, out GamepadStateSnapshot state);
    void SetVibration(int userIndex, GamepadRumbleState rumble);
}
