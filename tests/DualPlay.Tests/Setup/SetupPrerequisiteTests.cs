using DualPlay.Setup.Checks;
using Xunit;

namespace DualPlay.Tests.Setup;

public sealed class SetupPrerequisiteTests
{
    [Fact]
    public void PrerequisiteChecker_ReturnsExpectedItemsWithRuntimeVerified()
    {
        var checker = new PrerequisiteChecker();
        var report = checker.CheckAll();

        Assert.NotEmpty(report.Items);
        var dotnet = report.Items.Single(i => i.Id == "dotnet8");
        Assert.True(dotnet.IsInstalled);
        Assert.True(dotnet.IsRequired);

        Assert.Contains(report.Items, i => i.Id == "vigembus" && i.IsRequired);
        Assert.Contains(report.Items, i => i.Id == "hidhide" && i.IsRequired);
        Assert.Contains(report.Items, i => i.Id == "interception" && !i.IsRequired && i.RequiresRebootOnInstall);
    }
}
