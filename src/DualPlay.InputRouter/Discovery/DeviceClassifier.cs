using System.Text.RegularExpressions;
using DualPlay.Core.Models;

namespace DualPlay.InputRouter.Discovery;

/// <summary>
/// Lógica pura de classificação de dispositivos HID/RawInput para Xbox, DualSense, DualShock 4, Genérico, Mouse e Teclado.
/// </summary>
public static partial class DeviceClassifier
{
    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidRegex();

    [GeneratedRegex(@"PID_([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PidRegex();

    public static InputDeviceInfo Classify(
        string deviceInstanceId,
        string hardwareId,
        string? friendlyName,
        ushort? rawInputType = null,
        ushort? usagePage = null,
        ushort? usage = null,
        bool isConnected = true)
    {
        var combined = $"{deviceInstanceId} {hardwareId}".ToUpperInvariant();
        var nameUpper = (friendlyName ?? string.Empty).ToUpperInvariant();

        var vid = ExtractHex(VidRegex(), combined);
        var pid = ExtractHex(PidRegex(), combined);

        var isVirtual = combined.Contains("VIGEM", StringComparison.Ordinal)
                        || combined.Contains("NEFARIUS", StringComparison.Ordinal)
                        || combined.StartsWith("ROOT\\", StringComparison.Ordinal)
                        || combined.StartsWith("SWD\\", StringComparison.Ordinal)
                        || nameUpper.Contains("VIGEM", StringComparison.Ordinal)
                        || (nameUpper.Contains("VIRTUAL", StringComparison.Ordinal) && nameUpper.Contains("CONTROLLER", StringComparison.Ordinal));

        var transport = DetectTransport(combined, isVirtual);
        var category = DetectCategory(combined, nameUpper, vid, pid, rawInputType, usagePage, usage);

        var displayName = string.IsNullOrWhiteSpace(friendlyName)
            ? BuildFallbackName(category, vid, pid)
            : friendlyName.Trim();

        return new InputDeviceInfo(
            deviceInstanceId,
            hardwareId,
            displayName,
            vid,
            pid,
            category,
            transport,
            isVirtual,
            isConnected);
    }

    private static string ExtractHex(Regex regex, string input)
    {
        var match = regex.Match(input);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }

    private static DeviceTransport DetectTransport(string combinedUpper, bool isVirtual)
    {
        if (isVirtual)
        {
            return DeviceTransport.Virtual;
        }

        if (combinedUpper.Contains("BTHENUM", StringComparison.Ordinal)
            || combinedUpper.Contains("BTHLEDEVICE", StringComparison.Ordinal)
            || combinedUpper.Contains("BLUETOOTH", StringComparison.Ordinal)
            || combinedUpper.Contains("{00001124-", StringComparison.Ordinal))
        {
            return DeviceTransport.Bluetooth;
        }

        if (combinedUpper.Contains("USB\\", StringComparison.Ordinal)
            || combinedUpper.Contains("HID\\VID_", StringComparison.Ordinal))
        {
            return DeviceTransport.Usb;
        }

        return DeviceTransport.Unknown;
    }

    private static InputDeviceCategory DetectCategory(
        string combinedUpper,
        string nameUpper,
        string vid,
        string pid,
        ushort? rawInputType,
        ushort? usagePage,
        ushort? usage)
    {
        // Sony PlayStation DualSense / DualShock 4 (VID 054C)
        if (vid == "054C")
        {
            if (pid is "0CE6" or "0DF2")
            {
                return InputDeviceCategory.GamepadDualSense;
            }

            if (pid is "05C4" or "09CC" or "0BA0")
            {
                return InputDeviceCategory.GamepadDualShock4;
            }
        }

        // Microsoft Xbox (VID 045E) ou interface XInput IG_XX
        if ((vid == "045E" && (combinedUpper.Contains("IG_", StringComparison.Ordinal)
                               || nameUpper.Contains("XBOX", StringComparison.Ordinal)
                               || nameUpper.Contains("CONTROLLER", StringComparison.Ordinal)
                               || usage is 0x04 or 0x05))
            || combinedUpper.Contains("&IG_", StringComparison.Ordinal)
            || nameUpper.Contains("XBOX", StringComparison.Ordinal)
            || nameUpper.Contains("XINPUT", StringComparison.Ordinal))
        {
            return InputDeviceCategory.GamepadXbox;
        }

        // RawInput explicit types: 0 = Mouse, 1 = Keyboard
        if (rawInputType == 0)
        {
            return InputDeviceCategory.Mouse;
        }

        if (rawInputType == 1)
        {
            return InputDeviceCategory.Keyboard;
        }

        // HID Generic Desktop Usage Page (0x01): 0x02 = Mouse, 0x04 = Joystick, 0x05 = Gamepad, 0x06 = Keyboard
        if (usagePage == 0x01)
        {
            switch (usage)
            {
                case 0x02:
                    return InputDeviceCategory.Mouse;
                case 0x06:
                    return InputDeviceCategory.Keyboard;
                case 0x04:
                case 0x05:
                    return InputDeviceCategory.GamepadGeneric;
            }
        }

        if (nameUpper.Contains("DUALSENSE", StringComparison.Ordinal))
        {
            return InputDeviceCategory.GamepadDualSense;
        }

        if (nameUpper.Contains("DUALSHOCK", StringComparison.Ordinal) || nameUpper.Contains("WIRELESS CONTROLLER", StringComparison.Ordinal))
        {
            return InputDeviceCategory.GamepadDualShock4;
        }

        if (nameUpper.Contains("GAMEPAD", StringComparison.Ordinal)
            || nameUpper.Contains("JOYSTICK", StringComparison.Ordinal)
            || nameUpper.Contains("CONTROLLER", StringComparison.Ordinal)
            || nameUpper.Contains("8BITDO", StringComparison.Ordinal))
        {
            return InputDeviceCategory.GamepadGeneric;
        }

        if (nameUpper.Contains("MOUSE", StringComparison.Ordinal))
        {
            return InputDeviceCategory.Mouse;
        }

        if (nameUpper.Contains("KEYBOARD", StringComparison.Ordinal) || nameUpper.Contains("TECLADO", StringComparison.Ordinal))
        {
            return InputDeviceCategory.Keyboard;
        }

        return InputDeviceCategory.Unknown;
    }

    private static string BuildFallbackName(InputDeviceCategory category, string vid, string pid)
    {
        var label = category switch
        {
            InputDeviceCategory.GamepadXbox => "Controle Xbox",
            InputDeviceCategory.GamepadDualSense => "Controle DualSense",
            InputDeviceCategory.GamepadDualShock4 => "Controle DualShock 4",
            InputDeviceCategory.GamepadGeneric => "Controle Genérico",
            InputDeviceCategory.Mouse => "Mouse HID",
            InputDeviceCategory.Keyboard => "Teclado HID",
            _ => "Dispositivo HID"
        };

        return !string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid)
            ? $"{label} ({vid}:{pid})"
            : label;
    }
}
