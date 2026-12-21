using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.Service.Safety;
using DualPlay.Service.Session;
using DualPlay.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DualPlay.Tests.Safety;

public sealed class WatchdogRollbackTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dualplay_wd_{Guid.NewGuid():N}");

    public WatchdogRollbackTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RecoverPendingStateAsync_UnhidesDevicesAndClearsState_AfterUnexpectedShutdown()
    {
        var recoveryStore = new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json"));
        await recoveryStore.SaveAsync(new RecoveryState
        {
            HasPendingRecovery = true,
            SessionId = "crashed-session",
            CloakedDeviceInstanceIds = new List<string> { @"HID\VID_045E&PID_0B12\1", @"HID\VID_054C&PID_0CE6\2" },
            RoutedAudioProcessIds = new List<int> { 777 }
        });

        var hidCloaker = new FakeHidCloaker();
        var vigem = new FakeVirtualGamepadService();
        var interception = new FakeInterceptionBridge();
        var audio = new FakeAudioRouter();
        var orchestrator = new SessionOrchestrator(
            new FakeDisplayDiscovery(),
            new FakeInputDeviceMonitor(),
            hidCloaker,
            vigem,
            interception,
            audio,
            recoveryStore,
            new[] { new FakeSessionHostStrategy() },
            NullLogger<SessionOrchestrator>.Instance);

        var watchdog = new SafetyWatchdogService(
            recoveryStore,
            hidCloaker,
            vigem,
            interception,
            audio,
            orchestrator,
            NullLogger<SafetyWatchdogService>.Instance);

        var alertRaised = false;
        watchdog.WatchdogAlertRaised += (_, _) => alertRaised = true;

        await watchdog.RecoverPendingStateAsync();

        Assert.True(alertRaised);
        Assert.Single(hidCloaker.UnhideAllCalls);
        Assert.Equal(2, hidCloaker.UnhideAllCalls[0].Count);
        Assert.Equal(1, interception.StopCallCount);
        Assert.Equal(1, vigem.DestroyAllCallCount);
        Assert.Single(audio.RestoreCalls);

        var postState = await recoveryStore.LoadAsync();
        Assert.False(postState.HasPendingRecovery);
    }

    [Fact]
    public async Task EvaluateHeartbeatAsync_TriggersEmergencyRollback_WhenUiHeartbeatTimesOut()
    {
        var recoveryStore = new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json"));
        var hidCloaker = new FakeHidCloaker();
        var vigem = new FakeVirtualGamepadService();
        var interception = new FakeInterceptionBridge();
        var audio = new FakeAudioRouter();
        var strategy = new FakeSessionHostStrategy();

        var orchestrator = new SessionOrchestrator(
            new FakeDisplayDiscovery(),
            new FakeInputDeviceMonitor(),
            hidCloaker,
            vigem,
            interception,
            audio,
            recoveryStore,
            new[] { strategy },
            NullLogger<SessionOrchestrator>.Instance);

        var watchdog = new SafetyWatchdogService(
            recoveryStore,
            hidCloaker,
            vigem,
            interception,
            audio,
            orchestrator,
            NullLogger<SafetyWatchdogService>.Instance);

        watchdog.RecordHeartbeat("s1");
        await orchestrator.StartSessionAsync(new DualPlayProfile
        {
            TargetDisplayId = @"\\.\DISPLAY2",
            TargetAudioEndpointId = "endpoint-tv-hdmi",
            AssignedDeviceInstanceIds = new List<string> { @"HID\VID_045E&PID_0B12\1" },
            Strategy = SessionStrategyKind.VirtualDisplayHost
        });

        Assert.Equal(SessionLifecycleState.Active, orchestrator.GetCurrentStatus().State);
        Assert.Single(hidCloaker.HiddenDevices);

        var triggered = await watchdog.EvaluateHeartbeatAsync(
            DateTimeOffset.UtcNow.AddSeconds(15),
            TimeSpan.FromSeconds(5));

        Assert.True(triggered);
        Assert.Equal(SessionLifecycleState.Idle, orchestrator.GetCurrentStatus().State);
        Assert.Empty(hidCloaker.HiddenDevices);
        Assert.Equal(0, vigem.ActiveCount);
        Assert.True(strategy.StopCalled);
    }
}
