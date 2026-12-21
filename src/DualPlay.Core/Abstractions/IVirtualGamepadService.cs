namespace DualPlay.Core.Abstractions;

public interface IVirtualGamepadService : IDisposable
{
    bool IsAvailable { get; }
    int ActiveCount { get; }

    Task<string> CreateVirtualXbox360Async(string sourceDeviceId, CancellationToken ct = default);
    Task<string> CreateVirtualDualShock4Async(string sourceDeviceId, CancellationToken ct = default);
    Task DestroyAllAsync(CancellationToken ct = default);
}
