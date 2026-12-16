using System.Net.Http.Json;
using FoxMem.Web.Contracts;
using FoxMem.Web.Models;

namespace FoxMem.Web.Services;

public sealed class FoxMemApiClient : IFoxMemApiClient
{
    private readonly HttpClient _httpClient;

    public FoxMemApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<MemoryDto[]> GetMemoriesAsync(CancellationToken cancellationToken = default)
    {
        return await _httpClient.GetFromJsonAsync<MemoryDto[]>(
            "api/memories",
            cancellationToken)
            ?? throw new InvalidDataException(
                "Empty memory response.");
    }

    public async Task<MemoryCandidateDto[]> GetPendingCandidatesAsync(CancellationToken cancellationToken = default)
    {
        var response = await _httpClient
            .GetFromJsonAsync<CandidateListResponse>(
                "api/memory-candidates?status=pending&limit=100",
                cancellationToken);

        return response?.Candidates
            ?? throw new InvalidDataException(
                "Empty candidate response.");
    }

    public async Task<DashboardSnapshot> GetDashboardAsync(CancellationToken cancellationToken = default)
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
