namespace DualPlay.Core.Models;

/// <summary>
/// Descreve um monitor físico ou virtual detectado no sistema.
/// </summary>
public sealed record DisplayMonitorInfo(
    string Id,
    string DeviceName,
    string FriendlyName,
    bool IsPrimary,
    int X,
    int Y,
    int Width,
    int Height,
    int RefreshRateHz,
    bool IsVirtual,
    string ConnectionType)
{
    public string ResolutionLabel => $"{Width}x{Height} @ {RefreshRateHz}Hz";
    public string DisplayLabel => $"{FriendlyName} ({DeviceName} • {Width}x{Height} @ {RefreshRateHz}Hz)";
}
