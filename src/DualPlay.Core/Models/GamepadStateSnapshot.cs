namespace DualPlay.Core.Models;

/// <summary>
/// Snapshot imutável de um estado XInput lido de um controle físico.
/// </summary>
public readonly record struct GamepadStateSnapshot(
    uint PacketNumber,
    ushort Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY);

/// <summary>
/// Intensidade de vibração (motores esquerdo/grave e direito/agudo) de 0 a 255.
/// </summary>
public readonly record struct GamepadRumbleState(byte LargeMotor, byte SmallMotor);
