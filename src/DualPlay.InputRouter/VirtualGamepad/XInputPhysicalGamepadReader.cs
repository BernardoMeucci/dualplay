using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.InputRouter.Interop;

namespace DualPlay.InputRouter.VirtualGamepad;

/// <summary>
/// Lê estados e aplica vibração em controles físicos compatíveis com XInput (xinput1_4.dll).
/// </summary>
public sealed class XInputPhysicalGamepadReader : IPhysicalGamepadReader
{
    public IReadOnlyList<int> GetConnectedUserIndices()
    {
        var connected = new List<int>(XInputNative.MAX_USER_COUNT);
        for (var i = 0; i < XInputNative.MAX_USER_COUNT; i++)
        {
            if (TryReadState(i, out _))
            {
                connected.Add(i);
            }
        }

        return connected;
    }

    public bool TryReadState(int userIndex, out GamepadStateSnapshot state)
    {
        state = default;
        if (userIndex is < 0 or >= XInputNative.MAX_USER_COUNT)
        {
            return false;
        }

        try
        {
            var result = XInputNative.XInputGetState((uint)userIndex, out var nativeState);
            if (result != XInputNative.ERROR_SUCCESS)
            {
                return false;
            }

            var gp = nativeState.Gamepad;
            state = new GamepadStateSnapshot(
                nativeState.dwPacketNumber,
                gp.wButtons,
                gp.bLeftTrigger,
                gp.bRightTrigger,
                gp.sThumbLX,
                gp.sThumbLY,
                gp.sThumbRX,
                gp.sThumbRY);
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    public void SetVibration(int userIndex, GamepadRumbleState rumble)
    {
        if (userIndex is < 0 or >= XInputNative.MAX_USER_COUNT)
        {
            return;
        }

        try
        {
            var vibration = new XInputNative.XINPUT_VIBRATION
            {
                wLeftMotorSpeed = (ushort)(rumble.LargeMotor * 257),
                wRightMotorSpeed = (ushort)(rumble.SmallMotor * 257)
            };
            XInputNative.XInputSetState((uint)userIndex, ref vibration);
        }
        catch (DllNotFoundException)
        {
            // Sistema sem xinput1_4.dll
        }
    }
}
