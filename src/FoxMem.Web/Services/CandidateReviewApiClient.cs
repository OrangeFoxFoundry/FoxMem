using System.Net;
using System.Net.Http.Json;
using FoxMem.Web.Contracts;

namespace FoxMem.Web.Services;

public sealed class CandidateReviewApiClient : ICandidateReviewApiClient
{
    private readonly HttpClient _httpClient;

    public CandidateReviewApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    private const string CandidatePath = "api/memory-candidates";

    public async Task<CandidateReviewItem[]> ListAsync(string status, CancellationToken ct = default)
    {
        if (status is not ("pending" or "approved" or "rejected" or "all"))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }
        using var response = await _httpClient.GetAsync($"{CandidatePath}?status={status}&limit=100", ct);
        var result = await ReadAsync<CandidateReviewList>(response, ct);
        return result.Candidates ?? [];
    }

    public async Task<CandidateReviewOutcome> ReviewAsync(Guid id, bool approve, CancellationToken ct = default)
    {
        var action = approve ? "approve" : "reject";
        using var response = await _httpClient.PostAsync($"{CandidatePath}/{id}/{action}", null, ct);
        return await ReadAsync<CandidateReviewOutcome>(response, ct);
    }

    public async Task<CandidateResolutionReport?> GetResolutionAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync($"{CandidatePath}/{id}/resolution", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var report = await ReadAsync<CandidateResolutionReport>(response, ct);
        // Stored reports contain IDs/relationships, not a historical copy of memory text.
        // Fetch current records to provide context without presenting them as snapshots.
        var comparisons = await Task.WhenAll((report.Comparisons ?? []).Select(
            comparison => AddCurrentMemoryAsync(comparison, ct)));
        return report with { Comparisons = comparisons };
    }

    public async Task<CandidateResolutionReport> ResolveAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsync($"{CandidatePath}/{id}/resolve", null, ct);
        return await ReadAsync<CandidateResolutionReport>(response, ct);
    }

    private async Task<CandidateComparison> AddCurrentMemoryAsync(CandidateComparison comparison, CancellationToken ct)
    {
        if (comparison.Content is not null)
        {
            return comparison;
        }

        using var response = await _httpClient.GetAsync($"api/memories/{comparison.MemoryId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return comparison;
        }

        var memory = await ReadAsync<CandidateComparedMemory>(response, ct);
        return comparison with { Subject = memory.Subject, Content = memory.Content };
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
            ?? throw new InvalidDataException("The API returned an empty review response.");
    }
}
