namespace DualPlay.Core.Models;

public enum SessionStrategyKind
{
    Auto = 0,
    VirtualDisplayHost = 1,
    RdpLoopback = 2,
    Simulated = 3
}

public enum TvLauncherKind
{
    None = 0,
    SteamBigPicture = 1,
    PlayniteFullscreen = 2,
    CustomExecutable = 3
}

/// <summary>
/// Perfil salvo pelo usuário contendo o mapeamento de display, áudio e dispositivos da TV.
/// </summary>
public sealed class DualPlayProfile
{
    public string ProfileId { get; set; } = "default-tv";
    public string Name { get; set; } = "Perfil TV Principal";
    public string? TargetDisplayId { get; set; }
    public string? TargetAudioEndpointId { get; set; }
    public List<string> AssignedDeviceInstanceIds { get; set; } = new();
    public bool EnableInterceptionForKeyboardMouse { get; set; }
    public bool LockCursorToPrimaryMonitor { get; set; }
    public bool KeepTvGameFocusedInBackground { get; set; } = true;
    public SessionStrategyKind Strategy { get; set; } = SessionStrategyKind.Auto;
    public TvLauncherKind LauncherKind { get; set; } = TvLauncherKind.SteamBigPicture;
    public string? CustomLauncherPath { get; set; }
    public bool AutoStartLauncher { get; set; } = true;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
