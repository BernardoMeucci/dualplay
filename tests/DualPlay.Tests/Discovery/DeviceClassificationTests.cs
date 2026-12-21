using DualPlay.Core.Models;
using DualPlay.InputRouter.Discovery;
using Xunit;

namespace DualPlay.Tests.Discovery;

public sealed class DeviceClassificationTests
{
    [Fact]
    public void Classify_IdentifiesXboxUsbController()
    {
        var result = DeviceClassifier.Classify(
            @"HID\VID_045E&PID_0B12&IG_00\7&1234",
            @"HID\VID_045E&PID_0B12",
            "Xbox Wireless Controller");

        Assert.Equal(InputDeviceCategory.GamepadXbox, result.Category);
        Assert.Equal(DeviceTransport.Usb, result.Transport);
        Assert.Equal("045E", result.VendorId);
        Assert.Equal("0B12", result.ProductId);
        Assert.False(result.IsVirtual);
        Assert.True(result.IsGamepad);
    }

    [Fact]
    public void Classify_IdentifiesDualSenseBluetoothController()
    {
        var result = DeviceClassifier.Classify(
            @"HID\BTHENUM\VID_054C&PID_0CE6\8&ABCD",
            @"HID\VID_054C&PID_0CE6",
            "Wireless Controller");

        Assert.Equal(InputDeviceCategory.GamepadDualSense, result.Category);
        Assert.Equal(DeviceTransport.Bluetooth, result.Transport);
        Assert.Equal("054C", result.VendorId);
        Assert.Equal("0CE6", result.ProductId);
        Assert.False(result.IsVirtual);
    }

    [Fact]
    public void Classify_MarksViGEmVirtualControllerAsVirtual()
    {
        var result = DeviceClassifier.Classify(
            @"HID\VIGEMBUS\VID_045E&PID_028E\1",
            @"HID\VIGEM_X360",
            "Controller (Xbox 360 For Windows)");

        Assert.True(result.IsVirtual);
        Assert.Equal(DeviceTransport.Virtual, result.Transport);
    }

    [Fact]
    public void Classify_IdentifiesMouseAndKeyboardFromRawInputTypes()
    {
        var mouse = DeviceClassifier.Classify(@"HID\VID_046D&PID_C08B\1", @"HID\VID_046D&PID_C08B", "G502 HERO", rawInputType: 0);
        var keyboard = DeviceClassifier.Classify(@"HID\BTHENUM\VID_046D&PID_B35B\2", @"HID\VID_046D&PID_B35B", "MX Keys", rawInputType: 1);

        Assert.Equal(InputDeviceCategory.Mouse, mouse.Category);
        Assert.True(mouse.IsKeyboardOrMouse);

        Assert.Equal(InputDeviceCategory.Keyboard, keyboard.Category);
        Assert.Equal(DeviceTransport.Bluetooth, keyboard.Transport);
        Assert.True(keyboard.IsKeyboardOrMouse);
    }
}
