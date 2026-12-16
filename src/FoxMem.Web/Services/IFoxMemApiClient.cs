using FoxMem.Web.Contracts;
using FoxMem.Web.Models;

namespace FoxMem.Web.Services;

public interface IFoxMemApiClient
{
    Task<MemoryDto[]> GetMemoriesAsync(
        CancellationToken cancellationToken = default);

    Task<MemoryCandidateDto[]> GetPendingCandidatesAsync(
        CancellationToken cancellationToken = default);

    Task<DashboardSnapshot> GetDashboardAsync(
        CancellationToken cancellationToken = default);
}
