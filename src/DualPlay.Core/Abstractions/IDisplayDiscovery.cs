using DualPlay.Core.Models;

namespace DualPlay.Core.Abstractions;

public interface IDisplayDiscovery
{
    Task<IReadOnlyList<DisplayMonitorInfo>> GetDisplaysAsync(CancellationToken ct = default);
}
