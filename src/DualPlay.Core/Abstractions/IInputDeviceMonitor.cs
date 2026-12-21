using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

public interface IInputDeviceMonitor : IDisposable
{
    event EventHandler<InputDeviceInfo>? DeviceConnected;
    event EventHandler<InputDeviceInfo>? DeviceDisconnected;

    Task<IReadOnlyList<InputDeviceInfo>> GetConnectedDevicesAsync(CancellationToken ct = default);
    void Start();
    void Stop();
}
