using Engram.Core.Models;

namespace Engram.Core.Abstractions;

public interface IMemoryResolver
{
    Task<MemoryResolutionResult> ResolveAsync(
        Memory existing,
        StoredMemoryCandidate proposed,
        CancellationToken cancellationToken = default);
}