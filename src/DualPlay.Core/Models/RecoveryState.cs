namespace DualPlay.Core.Models;

/// <summary>
/// Estado transacional persistido em disco para permitir rollback automático caso o serviço ou UI feche inesperadamente.
/// </summary>
public sealed class RecoveryState
{
    public bool HasPendingRecovery { get; set; }
    public string? SessionId { get; set; }
    public List<string> CloakedDeviceInstanceIds { get; set; } = new();
    public List<string> InterceptionDeviceIds { get; set; } = new();
    public int ActiveVirtualGamepadCount { get; set; }
    public List<int> RoutedAudioProcessIds { get; set; } = new();
    public int? ActiveWindowsSessionId { get; set; }
    public SessionStrategyKind ActiveStrategy { get; set; } = SessionStrategyKind.Auto;
    public DateTimeOffset RecordedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
