using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryResolutionStore
{
    Task<bool> SaveAsync(
        StoredMemoryResolution resolution,
        CancellationToken cancellationToken = default);

    Task<StoredMemoryResolution?> GetAsync(
        string userId,
        Guid candidateId,
        CancellationToken cancellationToken = default);
}
