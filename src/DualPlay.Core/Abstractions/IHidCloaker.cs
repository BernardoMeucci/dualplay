namespace DualPlay.Core.Abstractions;

public interface IHidCloaker
{
    bool IsAvailable { get; }

    Task EnsureApplicationWhitelistedAsync(string exePath, CancellationToken ct = default);
    Task HideDeviceAsync(string deviceInstanceId, CancellationToken ct = default);
    Task UnhideDeviceAsync(string deviceInstanceId, CancellationToken ct = default);
    Task UnhideAllAsync(IReadOnlyCollection<string> deviceInstanceIds, CancellationToken ct = default);
}
