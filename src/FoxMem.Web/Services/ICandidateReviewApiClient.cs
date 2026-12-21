using FoxMem.Web.Contracts;

namespace FoxMem.Web.Services;

public interface ICandidateReviewApiClient
{
    Task<CandidateReviewItem[]> ListAsync(string status, CancellationToken ct = default);
    Task<CandidateReviewOutcome> ReviewAsync(Guid id, bool approve, CancellationToken ct = default);
    Task<CandidateResolutionReport?> GetResolutionAsync(Guid id, CancellationToken ct = default);
    Task<CandidateResolutionReport> ResolveAsync(Guid id, CancellationToken ct = default);
}
