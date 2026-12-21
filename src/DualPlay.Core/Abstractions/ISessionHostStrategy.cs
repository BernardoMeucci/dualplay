using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

public sealed record SessionLaunchResult(
    int? WindowsSessionId,
    IReadOnlyList<int> TrackedProcessIds,
    string Description,
    IntPtr TargetWindowHandle = default);

public interface ISessionHostStrategy
{
    SessionStrategyKind Kind { get; }

    bool IsSupported();

    Task<SessionLaunchResult> StartAsync(
        DualPlayProfile profile,
        DisplayMonitorInfo targetDisplay,
        CancellationToken ct = default);

    Task StopAsync(SessionLaunchResult? activeLaunch, CancellationToken ct = default);
}
