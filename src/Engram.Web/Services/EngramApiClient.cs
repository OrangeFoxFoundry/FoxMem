using System.Net.Http.Json;
using Engram.Web.Contracts;
using Engram.Web.Models;

namespace Engram.Web.Services;

public sealed class EngramApiClient(HttpClient httpClient)
    : IEngramApiClient
{
    public async Task<MemoryDto[]> GetMemoriesAsync(
        CancellationToken cancellationToken = default)
    {
        return await httpClient.GetFromJsonAsync<MemoryDto[]>(
            "api/memories",
            cancellationToken)
            ?? throw new InvalidDataException(
                "Empty memory response.");
    }

    public async Task<MemoryCandidateDto[]> GetPendingCandidatesAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient
            .GetFromJsonAsync<CandidateListResponse>(
                "api/memory-candidates?status=pending&limit=100",
                cancellationToken);

        return response?.Candidates
            ?? throw new InvalidDataException(
                "Empty candidate response.");
    }

    public async Task<DashboardSnapshot> GetDashboardAsync(
        CancellationToken cancellationToken = default)
    {
        var memories = await GetMemoriesAsync(
            cancellationToken);

        var candidates = await GetPendingCandidatesAsync(
            cancellationToken);

        return new DashboardSnapshot(
            Memories: memories,
            PendingCandidates: candidates,
            RetrievedAt: DateTimeOffset.UtcNow);
    }
}