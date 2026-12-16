using Engram.Core.Models;

namespace Engram.Core.Abstractions;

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