using DualPlay.Core.Models;
using DualPlay.InputRouter.Interception;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DualPlay.Tests.InputRouter;

public sealed class TargetWindowInputInjectorTests
{
    [Fact]
    public void InjectMouse_ClampsVirtualCursorInsideTargetDisplayBounds()
    {
        var tvDisplay = new DisplayMonitorInfo(
            @"\\.\DISPLAY2",
            @"\\.\DISPLAY2",
            "TV HDMI",
            false,
            X: 2560,
            Y: 0,
            Width: 3840,
            Height: 2160,
            RefreshRateHz: 60,
            IsVirtual: false,
            ConnectionType: "HDMI");

        var injector = new TargetWindowInputInjector(NullLogger<TargetWindowInputInjector>.Instance);
        injector.SetTarget(IntPtr.Zero, tvDisplay);

        Assert.Equal((2560 + 1920, 1080), injector.VirtualCursorPosition);

        // Tenta mover muito para a esquerda (tentando invadir Monitor 1 em X < 2560) e para cima
        injector.InjectMouse(0, 0, 0, -5000, -5000);
        Assert.Equal((2560, 0), injector.VirtualCursorPosition);

        // Tenta mover além da borda direita/inferior da TV
        injector.InjectMouse(0, 0, 0, 9000, 9000);
        Assert.Equal((2560 + 3840 - 1, 2160 - 1), injector.VirtualCursorPosition);

        injector.ClearTarget();
        Assert.Equal((0, 0), injector.VirtualCursorPosition);
    }
}
