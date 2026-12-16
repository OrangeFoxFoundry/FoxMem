using Engram.Web.Contracts;
using Engram.Web.Models;

namespace Engram.Web.Services;

public interface IEngramApiClient
{
    Task<MemoryDto[]> GetMemoriesAsync(
        CancellationToken cancellationToken = default);

    Task<MemoryCandidateDto[]> GetPendingCandidatesAsync(
        CancellationToken cancellationToken = default);

    Task<DashboardSnapshot> GetDashboardAsync(
        CancellationToken cancellationToken = default);
}