using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;

namespace DualPlay.Service.Session;

/// <summary>
/// Estratégia determinística em memória para validação em máquina com apenas 1 monitor ou testes automatizados.
/// </summary>
public sealed class SimulatedSessionStrategy : ISessionHostStrategy
{
    public SessionStrategyKind Kind => SessionStrategyKind.Simulated;

    public bool IsSupported() => true;

    public Task<SessionLaunchResult> StartAsync(
        DualPlayProfile profile,
        DisplayMonitorInfo targetDisplay,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new SessionLaunchResult(
            WindowsSessionId: 99,
            TrackedProcessIds: Array.Empty<int>(),
            Description: $"Sessão simulada em {targetDisplay.FriendlyName} ({targetDisplay.ResolutionLabel})"));
    }

    public Task StopAsync(SessionLaunchResult? activeLaunch, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }
}
