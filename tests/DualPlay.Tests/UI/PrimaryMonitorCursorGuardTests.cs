using DualPlay.Core.Models;
using DualPlay.UI.Services;
using Xunit;

namespace DualPlay.Tests.UI;

public sealed class PrimaryMonitorCursorGuardTests
{
    private static readonly DisplayMonitorInfo PrimaryMonitor = new(
        @"\\.\DISPLAY1",
        @"\\.\DISPLAY1",
        "Monitor Principal",
        true,
        X: 0,
        Y: 0,
        Width: 1920,
        Height: 1080,
        RefreshRateHz: 60,
        IsVirtual: false,
        ConnectionType: "DisplayPort");

    private static readonly DisplayMonitorInfo TvMonitorLeft = new(
        @"\\.\DISPLAY2",
        @"\\.\DISPLAY2",
        "TV Secundária",
        false,
        X: -1080,
        Y: 0,
        Width: 1080,
        Height: 1920,
        RefreshRateHz: 60,
        IsVirtual: false,
        ConnectionType: "HDMI");

    [Fact]
    public void ShouldRescueCursor_ReturnsFalseInsidePrimary_AndTrueWhenPulledToTv()
    {
        Assert.False(PrimaryMonitorCursorGuard.ShouldRescueCursor(500, 500, PrimaryMonitor, TvMonitorLeft));
        Assert.True(PrimaryMonitorCursorGuard.ShouldRescueCursor(-540, 960, PrimaryMonitor, TvMonitorLeft));
        Assert.True(PrimaryMonitorCursorGuard.ShouldRescueCursor(2000, 500, PrimaryMonitor, TvMonitorLeft));
    }

    [Fact]
    public void ClampPointToDisplay_KeepsCoordinatesInsidePrimaryBounds()
    {
        Assert.Equal((0, 960), PrimaryMonitorCursorGuard.ClampPointToDisplay(-540, 960, PrimaryMonitor));
        Assert.Equal((1919, 1079), PrimaryMonitorCursorGuard.ClampPointToDisplay(2500, 1500, PrimaryMonitor));
        Assert.Equal((800, 600), PrimaryMonitorCursorGuard.ClampPointToDisplay(800, 600, PrimaryMonitor));
    }

    [Fact]
    public void IsPointInsideDisplay_ChecksExclusiveRightBottomEdges()
    {
        Assert.True(PrimaryMonitorCursorGuard.IsPointInsideDisplay(0, 0, PrimaryMonitor));
        Assert.True(PrimaryMonitorCursorGuard.IsPointInsideDisplay(1919, 1079, PrimaryMonitor));
        Assert.False(PrimaryMonitorCursorGuard.IsPointInsideDisplay(1920, 1080, PrimaryMonitor));
        Assert.True(PrimaryMonitorCursorGuard.IsPointInsideDisplay(-1, 500, TvMonitorLeft));
    }
}
