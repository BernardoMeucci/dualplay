namespace DualPlay.Core.Ipc;

public static class IpcConstants
{
    public const string DefaultPipeName = "DualPlayIPC";
    public const int MaxMessageSizeBytes = 4 * 1024 * 1024;
    public const int HeartbeatIntervalMs = 2000;
    public const int WatchdogHeartbeatTimeoutMs = 8000;
}
