using DualPlay.Core.Contracts;
using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using DualPlay.Service.Ipc;
using DualPlay.Service.Safety;
using DualPlay.Service.Session;
using DualPlay.Tests.Fakes;
using DualPlay.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DualPlay.Tests.Ipc;

public sealed class NamedPipeIpcIntegrationTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dualplay_ipc_test_{Guid.NewGuid():N}");
    private readonly string _pipeName = $"DualPlayIPC_Test_{Guid.NewGuid():N}";
    private readonly FakeInputDeviceMonitor _deviceMonitor = new();
    private NamedPipeIpcServer? _server;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);

        var profileStore = new JsonProfileStore(Path.Combine(_tempDir, "profiles.json"));
        var recoveryStore = new RecoveryStateStore(Path.Combine(_tempDir, "recovery_state.json"));
        var hidCloaker = new FakeHidCloaker();
        var vigem = new FakeVirtualGamepadService();
        var interception = new FakeInterceptionBridge();
        var audio = new FakeAudioRouter();
        var displays = new FakeDisplayDiscovery();
        var strategy = new FakeSessionHostStrategy();

        var orchestrator = new SessionOrchestrator(
            displays,
            _deviceMonitor,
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

        _server = new NamedPipeIpcServer(
            displays,
            _deviceMonitor,
            audio,
            hidCloaker,
            vigem,
            interception,
            profileStore,
            orchestrator,
            watchdog,
            NullLogger<NamedPipeIpcServer>.Instance,
            _pipeName,
            applyRestrictedAcl: false);

        _server.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_server != null)
        {
            await _server.DisposeAsync();
        }

        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Client_CanQuerySnapshot_SaveProfile_StartAndEmergencyStopSession()
    {
        await using var client = new NamedPipeIpcClient(_pipeName);
        var connected = await client.ConnectAsync(TimeSpan.FromSeconds(5));
        Assert.True(connected);

        var snapshot = await client.SendCommandAsync<SystemSnapshotDto>(IpcCommandNames.GetSystemSnapshot);
        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot!.Displays.Count);
        Assert.Equal(3, snapshot.InputDevices.Count);
        Assert.Equal(2, snapshot.AudioEndpoints.Count);

        var profile = new DualPlayProfile
        {
            ProfileId = "tv-sala",
            Name = "TV Sala",
            TargetDisplayId = @"\\.\DISPLAY2",
            TargetAudioEndpointId = "endpoint-tv-hdmi",
            AssignedDeviceInstanceIds = new List<string> { @"HID\VID_045E&PID_0B12\1" },
            Strategy = SessionStrategyKind.VirtualDisplayHost
        };

        var saveResult = await client.SendCommandAsync<OperationResultDto>(
            IpcCommandNames.SaveProfile,
            new SaveProfileRequest(profile));
        Assert.True(saveResult?.Success);

        var profiles = await client.SendCommandAsync<List<DualPlayProfile>>(IpcCommandNames.GetProfiles);
        Assert.NotNull(profiles);
        Assert.Contains(profiles!, p => p.ProfileId == "tv-sala");

        var startResult = await client.SendCommandAsync<OperationResultDto>(
            IpcCommandNames.StartSession,
            new StartSessionRequest(profile));
        Assert.True(startResult?.Success);
        Assert.Equal(SessionLifecycleState.Active, startResult?.Status?.State);

        var stopResult = await client.SendCommandAsync<OperationResultDto>(IpcCommandNames.EmergencyStop);
        Assert.True(stopResult?.Success);
        Assert.Equal(SessionLifecycleState.Idle, stopResult?.Status?.State);
    }

    [Fact]
    public async Task Server_BroadcastsDeviceConnectedEvent_ToConnectedClient()
    {
        await using var client = new NamedPipeIpcClient(_pipeName);
        Assert.True(await client.ConnectAsync(TimeSpan.FromSeconds(5)));

        var eventTcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += (_, env) =>
        {
            if (env.Name == IpcEventNames.DeviceConnected)
            {
                eventTcs.TrySetResult(env);
            }
        };

        var newGamepad = new InputDeviceInfo(
            @"HID\VID_054C&PID_0CE6\99",
            @"HID\VID_054C&PID_0CE6",
            "DualSense Player 2",
            "054C",
            "0CE6",
            InputDeviceCategory.GamepadDualSense,
            DeviceTransport.Usb,
            false,
            true);

        _deviceMonitor.SimulateConnect(newGamepad);

        var received = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var payload = received.DeserializePayload<DeviceChangedEventDto>();
        Assert.NotNull(payload);
        Assert.Equal("DualSense Player 2", payload!.Device.FriendlyName);
    }
}
