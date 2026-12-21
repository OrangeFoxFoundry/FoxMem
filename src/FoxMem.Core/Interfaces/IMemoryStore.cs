using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryStore
{
    Task<Memory?> GetAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Memory>> GetAllAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task UpsertAsync(
        Memory memory,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);
}
