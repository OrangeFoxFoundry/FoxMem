using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IVectorStore
{
    Task<bool> UpsertAsync(
        MemoryEmbedding embedding,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MemoryEmbedding>> GetAllAsync(
        string userId,
        string spaceId,
        CancellationToken cancellationToken = default);
}
