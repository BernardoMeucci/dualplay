namespace DualPlay.Core.Models;

/// <summary>
/// Descreve um dispositivo de saída de áudio WASAPI disponível.
/// </summary>
public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    bool IsDefault,
    bool IsHdmiOrDisplayAudio);
