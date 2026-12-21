using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.Service.Session;
using DualPlay.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DualPlay.Tests.Session;

public sealed class SessionOrchestratorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dualplay_orch_{Guid.NewGuid():N}");

    public SessionOrchestratorTests()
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
    public async Task StartSession_CoordinatesHidHide_ViGEm_Interception_AndAudioBinding()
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

        var profile = new DualPlayProfile
        {
            TargetDisplayId = @"\\.\DISPLAY2",
            TargetAudioEndpointId = "endpoint-tv-hdmi",
            EnableInterceptionForKeyboardMouse = true,
            AssignedDeviceInstanceIds = new List<string>
            {
                @"HID\VID_045E&PID_0B12\1",
                @"HID\VID_046D&PID_C08B\3"
            },
            Strategy = SessionStrategyKind.VirtualDisplayHost
        };

        var status = await orchestrator.StartSessionAsync(profile);

        Assert.Equal(SessionLifecycleState.Active, status.State);
        Assert.Single(hidCloaker.HiddenDevices);
        Assert.Equal(1, vigem.ActiveCount);
        Assert.True(interception.IsFiltering);
        Assert.Single(audio.BindCalls);
        Assert.Equal("endpoint-tv-hdmi", audio.BindCalls[0].EndpointId);
        Assert.True(strategy.StartCalled);

        var stopped = await orchestrator.StopSessionAsync();
        Assert.Equal(SessionLifecycleState.Idle, stopped.State);
        Assert.Empty(hidCloaker.HiddenDevices);
        Assert.False(interception.IsFiltering);
        Assert.Equal(0, vigem.ActiveCount);
    }

    [Fact]
    public async Task StartSession_RollsBackDevices_WhenStrategyThrows()
    {
        var recoveryStore = new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json"));
        var hidCloaker = new FakeHidCloaker();
        var vigem = new FakeVirtualGamepadService();
        var interception = new FakeInterceptionBridge();
        var audio = new FakeAudioRouter();
        var failingStrategy = new FakeSessionHostStrategy { ShouldThrowOnStart = true };

        var orchestrator = new SessionOrchestrator(
            new FakeDisplayDiscovery(),
            new FakeInputDeviceMonitor(),
            hidCloaker,
            vigem,
            interception,
            audio,
            recoveryStore,
            new[] { failingStrategy },
            NullLogger<SessionOrchestrator>.Instance);

        var profile = new DualPlayProfile
        {
            TargetDisplayId = @"\\.\DISPLAY2",
            AssignedDeviceInstanceIds = new List<string> { @"HID\VID_045E&PID_0B12\1" },
            Strategy = SessionStrategyKind.VirtualDisplayHost
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.StartSessionAsync(profile));

        Assert.Equal(SessionLifecycleState.Idle, orchestrator.GetCurrentStatus().State);
        Assert.Empty(hidCloaker.HiddenDevices);
        Assert.Equal(0, vigem.ActiveCount);

        var recovery = await recoveryStore.LoadAsync();
        Assert.False(recovery.HasPendingRecovery);
    }

    [Fact]
    public async Task StartSession_Throws_WhenNoSecondaryDisplayExists()
    {
        var displays = new FakeDisplayDiscovery();
        displays.Displays.RemoveAll(d => !d.IsPrimary);

        var orchestrator = new SessionOrchestrator(
            displays,
            new FakeInputDeviceMonitor(),
            new FakeHidCloaker(),
            new FakeVirtualGamepadService(),
            new FakeInterceptionBridge(),
            new FakeAudioRouter(),
            new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json")),
            new[] { new FakeSessionHostStrategy() },
            NullLogger<SessionOrchestrator>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orchestrator.StartSessionAsync(new DualPlayProfile()));
    }

    [Fact]
    public async Task StartSession_DoesNotCloakGamepad_WhenViGEmIsUnavailable()
    {
        var hidCloaker = new FakeHidCloaker();
        var vigem = new FakeVirtualGamepadService { IsAvailable = false };

        var orchestrator = new SessionOrchestrator(
            new FakeDisplayDiscovery(),
            new FakeInputDeviceMonitor(),
            hidCloaker,
            vigem,
            new FakeInterceptionBridge(),
            new FakeAudioRouter(),
            new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json")),
            new[] { new FakeSessionHostStrategy { Kind = SessionStrategyKind.Simulated } },
            NullLogger<SessionOrchestrator>.Instance);

        var status = await orchestrator.StartSessionAsync(new DualPlayProfile
        {
            TargetDisplayId = @"\\.\DISPLAY2",
            AssignedDeviceInstanceIds = new List<string> { @"HID\VID_045E&PID_0B12\1" },
            Strategy = SessionStrategyKind.Simulated
        });

        Assert.Equal(SessionLifecycleState.Active, status.State);
        Assert.Empty(hidCloaker.HiddenDevices);
    }

    [Fact]
    public void WasapiAudioRouter_FormatsSwdAudioPolicyPathCorrectly()
    {
        var path = DualPlay.Service.Audio.WasapiAudioRouter.ToAudioPolicyDevicePath(
            "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}");

        Assert.Equal(
            @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}#{e6327cad-dcec-4949-ae8a-991e976a79d2}",
            path);
    }
}
