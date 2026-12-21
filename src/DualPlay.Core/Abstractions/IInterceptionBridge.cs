namespace DualPlay.Core.Abstractions;

public interface IInterceptionBridge : IDisposable
{
    bool IsAvailable { get; }

    Task StartFilteringAsync(
        IReadOnlyCollection<string> deviceHardwareIds,
        Action onEmergencyShortcut,
        ITargetInputInjector? targetInjector = null,
        CancellationToken ct = default);

    Task StopFilteringAsync(CancellationToken ct = default);
}
