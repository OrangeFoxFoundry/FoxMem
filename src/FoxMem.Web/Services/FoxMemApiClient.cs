using System.Net;
using System.Net.Http.Json;
using FoxMem.Web.Contracts;
using FoxMem.Web.Models;

namespace FoxMem.Web.Services;

public sealed class FoxMemApiClient
{
    private readonly HttpClient _httpClient;

    public FoxMemApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<MemoryDto[]> GetMemoriesAsync(CancellationToken cancellationToken = default)
    {
        return await _httpClient.GetFromJsonAsync<MemoryDto[]>("api/memories", cancellationToken)
            ?? throw new InvalidDataException("Empty memory response.");
    }

    /// <summary>Saves a new memory. The API chooses its ID and dates.</summary>
    public async Task<MemoryDto> CreateMemoryAsync(MemoryDto memory, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/memories", memory, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<MemoryDto>(cancellationToken)
            ?? throw new InvalidDataException("Empty memory response.");
    }

    public async Task<SimilarMemoriesDto> FindSimilarAsync(string content, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/memories/similar", new { content }, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<SimilarMemoriesDto>(cancellationToken)
            ?? throw new InvalidDataException("Empty memory response.");
    }

    /// <summary>
    /// Replaces the whole memory. Pass a copy of the loaded record, as the API resets any field that is left out.
    /// </summary>
    public async Task<MemoryDto> UpdateMemoryAsync(MemoryDto memory, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PutAsJsonAsync($"api/memories/{memory.Id}", memory, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<MemoryDto>(cancellationToken)
            ?? throw new InvalidDataException("Empty memory response.");
    }

    public async Task DeleteMemoryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.DeleteAsync($"api/memories/{id}", cancellationToken);

        // Another tab or API client may have deleted it already.
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private async Task<MemoryCandidateDto[]> GetPendingCandidatesAsync(CancellationToken cancellationToken = default)
    {
        var response = await _httpClient
            .GetFromJsonAsync<CandidateListResponse>("api/memory-candidates?limit=100", cancellationToken);

        return response?.Candidates ?? throw new InvalidDataException("Empty candidate response.");
    }

    public async Task<DashboardSnapshot> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        var memories = await GetMemoriesAsync(cancellationToken);

        var candidates = await GetPendingCandidatesAsync(cancellationToken);

        return new DashboardSnapshot(
            Memories: memories,
            PendingCandidates: candidates,
            RetrievedAt: DateTimeOffset.UtcNow);
    }
}
