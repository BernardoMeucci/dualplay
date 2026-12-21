using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;

namespace DualPlay.Tests.Fakes;

public sealed class FakeDisplayDiscovery : IDisplayDiscovery
{
    public List<DisplayMonitorInfo> Displays { get; } = new()
    {
        new DisplayMonitorInfo(@"\\.\DISPLAY1", @"\\.\DISPLAY1", "Monitor Principal 144Hz", true, 0, 0, 2560, 1440, 144, false, "DisplayPort"),
        new DisplayMonitorInfo(@"\\.\DISPLAY2", @"\\.\DISPLAY2", "LG OLED TV (HDMI)", false, 2560, 0, 3840, 2160, 60, false, "HDMI")
    };

    public Task<IReadOnlyList<DisplayMonitorInfo>> GetDisplaysAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<DisplayMonitorInfo>>(Displays.ToList());
}

public sealed class FakeAudioRouter : IAudioRouter
{
    public List<AudioEndpointInfo> Endpoints { get; } = new()
    {
        new AudioEndpointInfo("endpoint-headset", "HyperX Cloud Headset", true, false),
        new AudioEndpointInfo("endpoint-tv-hdmi", "LG TV (NVIDIA High Definition Audio)", false, true)
    };

    public List<(IReadOnlyCollection<int> Pids, string EndpointId)> BindCalls { get; } = new();
    public List<IReadOnlyCollection<int>> RestoreCalls { get; } = new();

    public Task<IReadOnlyList<AudioEndpointInfo>> GetOutputEndpointsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(Endpoints.ToList());

    public Task BindProcessesToEndpointAsync(IReadOnlyCollection<int> pids, string endpointId, CancellationToken ct = default)
    {
        BindCalls.Add((pids.ToList(), endpointId));
        return Task.CompletedTask;
    }

    public Task RestoreProcessBindingsAsync(IReadOnlyCollection<int> pids, CancellationToken ct = default)
    {
        RestoreCalls.Add(pids.ToList());
        return Task.CompletedTask;
    }
}

public sealed class FakeInputDeviceMonitor : IInputDeviceMonitor
{
    public List<InputDeviceInfo> Devices { get; } = new()
    {
        new InputDeviceInfo(@"HID\VID_045E&PID_0B12\1", @"HID\VID_045E&PID_0B12", "Xbox Wireless Controller", "045E", "0B12", InputDeviceCategory.GamepadXbox, DeviceTransport.Usb, false, true),
        new InputDeviceInfo(@"HID\VID_054C&PID_0CE6\2", @"HID\VID_054C&PID_0CE6", "DualSense Wireless Controller", "054C", "0CE6", InputDeviceCategory.GamepadDualSense, DeviceTransport.Bluetooth, false, true),
        new InputDeviceInfo(@"HID\VID_046D&PID_C08B\3", @"HID\VID_046D&PID_C08B", "Logitech G502 Mouse", "046D", "C08B", InputDeviceCategory.Mouse, DeviceTransport.Usb, false, true)
    };

    public event EventHandler<InputDeviceInfo>? DeviceConnected;
    public event EventHandler<InputDeviceInfo>? DeviceDisconnected;

    public Task<IReadOnlyList<InputDeviceInfo>> GetConnectedDevicesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<InputDeviceInfo>>(Devices.ToList());

    public void SimulateConnect(InputDeviceInfo device)
    {
        Devices.Add(device);
        DeviceConnected?.Invoke(this, device);
    }

    public void SimulateDisconnect(InputDeviceInfo device)
    {
        Devices.RemoveAll(d => d.DeviceInstanceId == device.DeviceInstanceId);
        DeviceDisconnected?.Invoke(this, device with { IsConnected = false });
    }

    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
}

public sealed class FakeHidCloaker : IHidCloaker
{
    public bool IsAvailable { get; set; } = true;
    public List<string> WhitelistedApps { get; } = new();
    public HashSet<string> HiddenDevices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<IReadOnlyCollection<string>> UnhideAllCalls { get; } = new();

    public Task EnsureApplicationWhitelistedAsync(string exePath, CancellationToken ct = default)
    {
        WhitelistedApps.Add(exePath);
        return Task.CompletedTask;
    }

    public Task HideDeviceAsync(string deviceInstanceId, CancellationToken ct = default)
    {
        HiddenDevices.Add(deviceInstanceId);
        return Task.CompletedTask;
    }

    public Task UnhideDeviceAsync(string deviceInstanceId, CancellationToken ct = default)
    {
        HiddenDevices.Remove(deviceInstanceId);
        return Task.CompletedTask;
    }

    public Task UnhideAllAsync(IReadOnlyCollection<string> deviceInstanceIds, CancellationToken ct = default)
    {
        UnhideAllCalls.Add(deviceInstanceIds.ToList());
        foreach (var id in deviceInstanceIds)
        {
            HiddenDevices.Remove(id);
        }
        HiddenDevices.Clear();
        return Task.CompletedTask;
    }
}

public sealed class FakeVirtualGamepadService : IVirtualGamepadService
{
    public bool IsAvailable { get; set; } = true;
    public int ActiveCount => CreatedVirtualIds.Count;
    public List<string> CreatedVirtualIds { get; } = new();
    public int DestroyAllCallCount { get; private set; }

    public Task<string> CreateVirtualXbox360Async(string sourceDeviceId, CancellationToken ct = default)
    {
        var id = $"Fake-X360-{sourceDeviceId}";
        CreatedVirtualIds.Add(id);
        return Task.FromResult(id);
    }

    public Task<string> CreateVirtualDualShock4Async(string sourceDeviceId, CancellationToken ct = default)
    {
        var id = $"Fake-DS4-{sourceDeviceId}";
        CreatedVirtualIds.Add(id);
        return Task.FromResult(id);
    }

    public Task DestroyAllAsync(CancellationToken ct = default)
    {
        DestroyAllCallCount++;
        CreatedVirtualIds.Clear();
        return Task.CompletedTask;
    }

    public void Dispose() { }
}

public sealed class FakeInterceptionBridge : IInterceptionBridge
{
    public bool IsAvailable { get; set; } = true;
    public bool IsFiltering { get; private set; }
    public List<string> FilteredHardwareIds { get; } = new();
    public int StopCallCount { get; private set; }

    public Task StartFilteringAsync(
        IReadOnlyCollection<string> deviceHardwareIds,
        Action onEmergencyShortcut,
        ITargetInputInjector? targetInjector = null,
        CancellationToken ct = default)
    {
        IsFiltering = true;
        FilteredHardwareIds.AddRange(deviceHardwareIds);
        return Task.CompletedTask;
    }

    public Task StopFilteringAsync(CancellationToken ct = default)
    {
        StopCallCount++;
        IsFiltering = false;
        FilteredHardwareIds.Clear();
        return Task.CompletedTask;
    }

    public void Dispose() { }
}

public sealed class FakeSessionHostStrategy : ISessionHostStrategy
{
    public SessionStrategyKind Kind { get; init; } = SessionStrategyKind.VirtualDisplayHost;
    public bool ShouldThrowOnStart { get; set; }
    public bool StartCalled { get; private set; }
    public bool StopCalled { get; private set; }

    public bool IsSupported() => true;

    public Task<SessionLaunchResult> StartAsync(DualPlayProfile profile, DisplayMonitorInfo targetDisplay, CancellationToken ct = default)
    {
        StartCalled = true;
        if (ShouldThrowOnStart)
        {
            throw new InvalidOperationException("Falha simulada ao iniciar sessão na TV.");
        }

        return Task.FromResult(new SessionLaunchResult(12, new[] { 4242 }, "Sessão Fake Ativa"));
    }

    public Task StopAsync(SessionLaunchResult? activeLaunch, CancellationToken ct = default)
    {
        StopCalled = true;
        return Task.CompletedTask;
    }
}

public sealed class FakePhysicalGamepadReader : IPhysicalGamepadReader
{
    public List<int> ConnectedIndices { get; } = new() { 0 };
    public GamepadStateSnapshot CurrentState { get; set; }
    public List<(int UserIndex, GamepadRumbleState Rumble)> VibrationCalls { get; } = new();

    public IReadOnlyList<int> GetConnectedUserIndices() => ConnectedIndices.ToList();

    public bool TryReadState(int userIndex, out GamepadStateSnapshot state)
    {
        if (ConnectedIndices.Contains(userIndex))
        {
            state = CurrentState;
            return true;
        }

        state = default;
        return false;
    }

    public void SetVibration(int userIndex, GamepadRumbleState rumble)
    {
        VibrationCalls.Add((userIndex, rumble));
    }
}
