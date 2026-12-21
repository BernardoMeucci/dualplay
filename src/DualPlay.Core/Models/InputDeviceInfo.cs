namespace DualPlay.Core.Models;

public enum InputDeviceCategory
{
    Unknown = 0,
    GamepadXbox = 1,
    GamepadDualSense = 2,
    GamepadDualShock4 = 3,
    GamepadGeneric = 4,
    Mouse = 5,
    Keyboard = 6
}

public enum DeviceTransport
{
    Unknown = 0,
    Usb = 1,
    Bluetooth = 2,
    Virtual = 3
}

/// <summary>
/// Representa um dispositivo de entrada (gamepad, mouse ou teclado) detectado via PnP/RawInput.
/// </summary>
public sealed record InputDeviceInfo(
    string DeviceInstanceId,
    string HardwareId,
    string FriendlyName,
    string VendorId,
    string ProductId,
    InputDeviceCategory Category,
    DeviceTransport Transport,
    bool IsVirtual,
    bool IsConnected)
{
    public bool IsGamepad => Category is InputDeviceCategory.GamepadXbox
        or InputDeviceCategory.GamepadDualSense
        or InputDeviceCategory.GamepadDualShock4
        or InputDeviceCategory.GamepadGeneric;

    public bool IsKeyboardOrMouse => Category is InputDeviceCategory.Mouse or InputDeviceCategory.Keyboard;
}
