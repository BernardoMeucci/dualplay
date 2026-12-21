using DualPlay.Core.Models;

namespace DualPlay.Core.Contracts;

public static class IpcCommandNames
{
    public const string GetSystemSnapshot = "GetSystemSnapshot";
    public const string GetProfiles = "GetProfiles";
    public const string SaveProfile = "SaveProfile";
    public const string StartSession = "StartSession";
    public const string StopSession = "StopSession";
    public const string EmergencyStop = "EmergencyStop";
    public const string Heartbeat = "Heartbeat";
    public const string CheckPrerequisites = "CheckPrerequisites";
    public const string BindAudioProcess = "BindAudioProcess";
    public const string AttachFocusHook = "AttachFocusHook";
    public const string DetachAllFocusHooks = "DetachAllFocusHooks";
}

public sealed record SystemSnapshotDto(
    IReadOnlyList<DisplayMonitorInfo> Displays,
    IReadOnlyList<InputDeviceInfo> InputDevices,
    IReadOnlyList<AudioEndpointInfo> AudioEndpoints,
    SessionStatus SessionStatus,
    bool HidHideAvailable,
    bool ViGEmAvailable,
    bool InterceptionAvailable);

public sealed record StartSessionRequest(DualPlayProfile Profile);

public sealed record SaveProfileRequest(DualPlayProfile Profile);

public sealed record HeartbeatRequest(string? SessionId, DateTimeOffset SentAtUtc);

public sealed record BindAudioProcessRequest(int ProcessId, string AudioEndpointId);

public sealed record AttachFocusHookRequest(int ProcessId);

public sealed record OperationResultDto(bool Success, string Message, SessionStatus? Status = null);
