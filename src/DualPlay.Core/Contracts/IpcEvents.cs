using DualPlay.Core.Models;

namespace DualPlay.Core.Contracts;

public static class IpcEventNames
{
    public const string DeviceConnected = "DeviceConnected";
    public const string DeviceDisconnected = "DeviceDisconnected";
    public const string SessionStateChanged = "SessionStateChanged";
    public const string WatchdogAlert = "WatchdogAlert";
}

public sealed record DeviceChangedEventDto(InputDeviceInfo Device, DateTimeOffset OccurredAtUtc);

public sealed record WatchdogAlertDto(string Severity, string Message, DateTimeOffset OccurredAtUtc);
