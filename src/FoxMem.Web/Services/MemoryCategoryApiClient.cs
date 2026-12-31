using System.Net.Http.Json;
using FoxMem.Web.Contracts;

namespace FoxMem.Web.Services;

public sealed class MemoryCategoryApiClient
{
    private readonly HttpClient _httpClient;

    public MemoryCategoryApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// Asks a model how to file a memory. Nothing changes until it is applied. Only pass an online model if the user
    /// agreed to send it this memory, and only set overBudget if they agreed to go over this month's budget.
    /// </summary>
    public async Task<MemoryCategoriesDto> SuggestAsync(Guid id, IEnumerable<string> subjects, CancellationToken ct,
        string? onlineModel = null, bool overBudget = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/memories/{id}/suggest-categories")
        {
            Content = JsonContent.Create(new { subjects, model = onlineModel })
        };
        ChatApiClient.AllowOnline(request, overBudget);
        using var response = await _httpClient.SendAsync(request, ct);
        if (onlineModel is not null)
        {
            await ChatApiClient.ThrowOnlineErrorAsync(response, ct);
        }

        return await ReadAsync<MemoryCategoriesDto>(response, ct);
    }

    /// <returns>The IDs of the memories that changed. Any that were edited since are left out.</returns>
    public async Task<Guid[]> ApplyAsync(Guid runId, IEnumerable<MemoryCategoryChangeDto> changes,
        CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/memories/categories", new { runId, changes }, ct);
        return (await ReadAsync<ApplyResult>(response, ct)).Changed;
    }

    /// <summary>Returns null if there is nothing to undo.</summary>
    public async Task<MemoryCategoryUndoDto?> GetUndoAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync("api/memories/categories/undo", ct);
        return (await ReadAsync<UndoState>(response, ct)).Undo;
    }

    /// <returns>How many memories went back to their earlier categories.</returns>
    public async Task<int> UndoAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsync("api/memories/categories/undo", null, ct);
        return (await ReadAsync<UndoResult>(response, ct)).Restored;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct)
            ?? throw new InvalidDataException("Empty memory response.");
    }

    private sealed record ApplyResult(Guid[] Changed);
    private sealed record UndoState(MemoryCategoryUndoDto? Undo);
    private sealed record UndoResult(int Restored);
}
