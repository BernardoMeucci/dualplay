using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

public interface IAudioRouter
{
    Task<IReadOnlyList<AudioEndpointInfo>> GetOutputEndpointsAsync(CancellationToken ct = default);
    Task BindProcessesToEndpointAsync(IReadOnlyCollection<int> pids, string endpointId, CancellationToken ct = default);
    Task RestoreProcessBindingsAsync(IReadOnlyCollection<int> pids, CancellationToken ct = default);
}
