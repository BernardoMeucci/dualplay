using DualPlay.Core.Models;
using DualPlay.InputRouter.Focus;
using Xunit;

namespace DualPlay.Tests.Focus;

public sealed class TvGameWindowDetectorTests
{
    [Fact]
    public void IsExcludedProcess_FiltersSystemAndDualPlayProcesses()
    {
        Assert.True(TvGameWindowDetector.IsExcludedProcess("explorer"));
        Assert.True(TvGameWindowDetector.IsExcludedProcess("DualPlay.UI.exe"));
        Assert.True(TvGameWindowDetector.IsExcludedProcess("dwm"));
        Assert.False(TvGameWindowDetector.IsExcludedProcess("HollowKnight"));
        Assert.False(TvGameWindowDetector.IsExcludedProcess("retroarch.exe"));
    }

    [Fact]
    public void IsWindowCenterInsideDisplay_DistinguishesMultiMonitorCoordinates()
    {
        var display1 = new DisplayMonitorInfo(@"\\.\DISPLAY1", @"\\.\DISPLAY1", "Principal", true, 0, 0, 1920, 1080, 60, false, "DP");
        var display2 = new DisplayMonitorInfo(@"\\.\DISPLAY2", @"\\.\DISPLAY2", "TV", false, -1080, 0, 1080, 1920, 60, false, "HDMI");
        var display3 = new DisplayMonitorInfo(@"\\.\DISPLAY3", @"\\.\DISPLAY3", "Monitor 3", false, -3000, 0, 1280, 720, 60, false, "DP");

        // Janela em fullscreen/borderless no DISPLAY2 (-1080..0, 0..1920)
        Assert.True(TvGameWindowDetector.IsWindowCenterInsideDisplay(-1080, 0, 0, 1920, display2));
        Assert.False(TvGameWindowDetector.IsWindowCenterInsideDisplay(-1080, 0, 0, 1920, display1));
        Assert.False(TvGameWindowDetector.IsWindowCenterInsideDisplay(-1080, 0, 0, 1920, display3));

        // Janela no DISPLAY3 (-3000..-1720)
        Assert.True(TvGameWindowDetector.IsWindowCenterInsideDisplay(-2900, 50, -1800, 700, display3));
        Assert.False(TvGameWindowDetector.IsWindowCenterInsideDisplay(-2900, 50, -1800, 700, display2));
    }

    [Fact]
    public void FocusHookDll_IsPresentInOutput_AndHasValidX64PeHeader()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "DualPlay.FocusHook.dll");
        Assert.True(File.Exists(dllPath), $"DualPlay.FocusHook.dll não encontrada em {dllPath}");

        using var fs = File.OpenRead(dllPath);
        using var br = new BinaryReader(fs);

        // MZ header
        Assert.Equal((ushort)0x5A4D, br.ReadUInt16());
        fs.Seek(0x3C, SeekOrigin.Begin);
        var peOffset = br.ReadInt32();
        fs.Seek(peOffset, SeekOrigin.Begin);

        // PE\0\0 + Machine AMD64 (0x8664)
        Assert.Equal(0x00004550u, br.ReadUInt32());
        Assert.Equal((ushort)0x8664, br.ReadUInt16());
    }

    [Fact]
    public void MatchesDisplay_PrefersExactMonitorDeviceName_EvenUnderDpiCoordinateMismatch()
    {
        var display2 = new DisplayMonitorInfo(@"\\.\DISPLAY2", @"\\.\DISPLAY2", "TV", false, -3000, 0, 1280, 720, 60, false, "HDMI");

        // Simula retângulo reportado sob escala DPI divergente (-1500 fora de [-3000..-1720]),
        // mas MonitorFromWindow confirmou \\.\DISPLAY2.
        Assert.True(TvGameWindowDetector.MatchesDisplay(@"\\.\DISPLAY2", -2000, 0, -1000, 720, display2));
        Assert.False(TvGameWindowDetector.MatchesDisplay(@"\\.\DISPLAY1", -2900, 0, -1800, 720, display2));
    }

    [Fact]
    public void DisplayMonitorInfo_DisplayLabel_IncludesDeviceNameAndResolution()
    {
        var display = new DisplayMonitorInfo(@"\\.\DISPLAY2", @"\\.\DISPLAY2", "Monitor TV", false, -3000, 0, 1280, 720, 60, false, "HDMI");

        Assert.Contains(@"\\.\DISPLAY2", display.DisplayLabel);
        Assert.Contains("1280x720 @ 60Hz", display.DisplayLabel);
    }

    [Fact]
    public void IsAutoExcludedNonGameProcess_FiltersBrowsersButAllowsGames()
    {
        Assert.True(TvGameWindowDetector.IsAutoExcludedNonGameProcess("chrome"));
        Assert.True(TvGameWindowDetector.IsAutoExcludedNonGameProcess("msedge.exe"));
        Assert.True(TvGameWindowDetector.IsAutoExcludedNonGameProcess("discord"));
        Assert.False(TvGameWindowDetector.IsAutoExcludedNonGameProcess("AC4BFSP"));
        Assert.False(TvGameWindowDetector.IsAutoExcludedNonGameProcess("Hades2.exe"));
    }

    [Fact]
    public void X86FocusHookAndInjector_ArePresentInOutput_AndHaveValid32BitPeHeaders()
    {
        var dll86 = Path.Combine(AppContext.BaseDirectory, "DualPlay.FocusHook.x86.dll");
        var inj86 = Path.Combine(AppContext.BaseDirectory, "DualPlay.Injector.x86.exe");

        Assert.True(File.Exists(dll86), $"DualPlay.FocusHook.x86.dll não encontrada em {dll86}");
        Assert.True(File.Exists(inj86), $"DualPlay.Injector.x86.exe não encontrado em {inj86}");

        foreach (var path in new[] { dll86, inj86 })
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            Assert.Equal((ushort)0x5A4D, br.ReadUInt16());
            fs.Seek(0x3C, SeekOrigin.Begin);
            var peOffset = br.ReadInt32();
            fs.Seek(peOffset, SeekOrigin.Begin);
            Assert.Equal(0x00004550u, br.ReadUInt32());
            Assert.Equal((ushort)0x014C, br.ReadUInt16()); // IMAGE_FILE_MACHINE_I386
        }
    }
}
