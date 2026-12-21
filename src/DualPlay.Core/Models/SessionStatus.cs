namespace DualPlay.Core.Models;

public enum SessionLifecycleState
{
    Idle = 0,
    Starting = 1,
    Active = 2,
    Stopping = 3,
    Faulted = 4
}

/// <summary>
/// Estado instantâneo da sessão isolada da TV.
/// </summary>
public sealed record SessionStatus(
    SessionLifecycleState State,
    string? SessionId,
    string? TargetDisplayId,
    string? TargetAudioEndpointId,
    SessionStrategyKind ActiveStrategy,
    IReadOnlyList<string> IsolatedDeviceIds,
    IReadOnlyList<int> TrackedProcessIds,
    DateTimeOffset? StartedAtUtc,
    string? LastError,
    int? ActiveWindowsSessionId = null)
{
    public static SessionStatus Idle(string? lastError = null) => new(
        SessionLifecycleState.Idle,
        null,
        null,
        null,
        SessionStrategyKind.Auto,
        Array.Empty<string>(),
        Array.Empty<int>(),
        null,
        lastError,
        null);
}
