using DualPlay.Core.Models;
using DualPlay.InputRouter.Interop;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace DualPlay.InputRouter.VirtualGamepad;

/// <summary>
/// Mapeia snapshots XInput para controles virtuais Xbox 360 e DualShock 4 do ViGEmBus.
/// </summary>
public static class GamepadStateMapper
{
    public static void ApplyToXbox360(GamepadStateSnapshot state, IXbox360Controller target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var b = state.Buttons;
        target.SetButtonState(Xbox360Button.A, (b & XInputNative.A) != 0);
        target.SetButtonState(Xbox360Button.B, (b & XInputNative.B) != 0);
        target.SetButtonState(Xbox360Button.X, (b & XInputNative.X) != 0);
        target.SetButtonState(Xbox360Button.Y, (b & XInputNative.Y) != 0);
        target.SetButtonState(Xbox360Button.Up, (b & XInputNative.DPAD_UP) != 0);
        target.SetButtonState(Xbox360Button.Down, (b & XInputNative.DPAD_DOWN) != 0);
        target.SetButtonState(Xbox360Button.Left, (b & XInputNative.DPAD_LEFT) != 0);
        target.SetButtonState(Xbox360Button.Right, (b & XInputNative.DPAD_RIGHT) != 0);
        target.SetButtonState(Xbox360Button.Start, (b & XInputNative.START) != 0);
        target.SetButtonState(Xbox360Button.Back, (b & XInputNative.BACK) != 0);
        target.SetButtonState(Xbox360Button.LeftShoulder, (b & XInputNative.LEFT_SHOULDER) != 0);
        target.SetButtonState(Xbox360Button.RightShoulder, (b & XInputNative.RIGHT_SHOULDER) != 0);
        target.SetButtonState(Xbox360Button.LeftThumb, (b & XInputNative.LEFT_THUMB) != 0);
        target.SetButtonState(Xbox360Button.RightThumb, (b & XInputNative.RIGHT_THUMB) != 0);

        target.SetSliderValue(Xbox360Slider.LeftTrigger, state.LeftTrigger);
        target.SetSliderValue(Xbox360Slider.RightTrigger, state.RightTrigger);

        target.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftThumbX);
        target.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftThumbY);
        target.SetAxisValue(Xbox360Axis.RightThumbX, state.RightThumbX);
        target.SetAxisValue(Xbox360Axis.RightThumbY, state.RightThumbY);

        target.SubmitReport();
    }

    public static void ApplyToDualShock4(GamepadStateSnapshot state, IDualShock4Controller target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var b = state.Buttons;
        target.SetButtonState(DualShock4Button.Cross, (b & XInputNative.A) != 0);
        target.SetButtonState(DualShock4Button.Circle, (b & XInputNative.B) != 0);
        target.SetButtonState(DualShock4Button.Square, (b & XInputNative.X) != 0);
        target.SetButtonState(DualShock4Button.Triangle, (b & XInputNative.Y) != 0);
        target.SetButtonState(DualShock4Button.ShoulderLeft, (b & XInputNative.LEFT_SHOULDER) != 0);
        target.SetButtonState(DualShock4Button.ShoulderRight, (b & XInputNative.RIGHT_SHOULDER) != 0);
        target.SetButtonState(DualShock4Button.ThumbLeft, (b & XInputNative.LEFT_THUMB) != 0);
        target.SetButtonState(DualShock4Button.ThumbRight, (b & XInputNative.RIGHT_THUMB) != 0);
        target.SetButtonState(DualShock4Button.Options, (b & XInputNative.START) != 0);
        target.SetButtonState(DualShock4Button.Share, (b & XInputNative.BACK) != 0);

        target.SetDPadDirection(MapDPadToDualShock4(b));

        target.SetSliderValue(DualShock4Slider.LeftTrigger, state.LeftTrigger);
        target.SetSliderValue(DualShock4Slider.RightTrigger, state.RightTrigger);

        target.SetAxisValue(DualShock4Axis.LeftThumbX, ShortAxisToByte(state.LeftThumbX, invert: false));
        target.SetAxisValue(DualShock4Axis.LeftThumbY, ShortAxisToByte(state.LeftThumbY, invert: true));
        target.SetAxisValue(DualShock4Axis.RightThumbX, ShortAxisToByte(state.RightThumbX, invert: false));
        target.SetAxisValue(DualShock4Axis.RightThumbY, ShortAxisToByte(state.RightThumbY, invert: true));

        target.SubmitReport();
    }

    public static DualShock4DPadDirection MapDPadToDualShock4(ushort buttons)
    {
        var up = (buttons & XInputNative.DPAD_UP) != 0;
        var down = (buttons & XInputNative.DPAD_DOWN) != 0;
        var left = (buttons & XInputNative.DPAD_LEFT) != 0;
        var right = (buttons & XInputNative.DPAD_RIGHT) != 0;

        if (up && right) return DualShock4DPadDirection.Northeast;
        if (up && left) return DualShock4DPadDirection.Northwest;
        if (down && right) return DualShock4DPadDirection.Southeast;
        if (down && left) return DualShock4DPadDirection.Southwest;
        if (up) return DualShock4DPadDirection.North;
        if (down) return DualShock4DPadDirection.South;
        if (right) return DualShock4DPadDirection.East;
        if (left) return DualShock4DPadDirection.West;
        return DualShock4DPadDirection.None;
    }

    public static byte ShortAxisToByte(short value, bool invert)
    {
        var scaled = (value + 32768) * 255 / 65535;
        var clamped = Math.Clamp(scaled, 0, 255);
        return invert ? (byte)(255 - clamped) : (byte)clamped;
    }
}
