using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IMemoryCandidateStore
{
    Task<bool> AddAsync(
        StoredMemoryCandidate candidate,
        CancellationToken cancellationToken = default);

    Task<StoredMemoryCandidate?> GetAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredMemoryCandidate>> ListAsync(
        string userId,
        CandidateStatus? status = CandidateStatus.Pending,
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<CandidateReviewResult> ReviewAsync(
        string userId,
        Guid id,
        bool approve,
        CancellationToken cancellationToken = default);
}
