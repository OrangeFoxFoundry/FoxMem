using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryRetriever
{
    Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
        string userId,
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default);
}
