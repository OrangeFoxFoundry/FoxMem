using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryReranker
{
    Task<IReadOnlyList<MemorySearchResult>> RerankAsync(
        string query,
        IReadOnlyList<MemorySearchResult> candidates,
        CancellationToken cancellationToken = default);
}
