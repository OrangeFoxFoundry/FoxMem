using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryResolver
{
    Task<MemoryResolutionResult> ResolveAsync(
        Memory existing,
        StoredMemoryCandidate proposed,
        CancellationToken cancellationToken = default);
}
