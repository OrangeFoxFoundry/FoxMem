using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.ModelManagement;

namespace FoxMem.Api;

/// <summary>
/// Chooses the memories to send with a message to an online model. The choice itself is made on this computer, and it
/// never loads a model.
/// </summary>
internal sealed class OnlineMemorySelector(IServiceProvider services, ILogger<OnlineMemorySelector> logger)
{
    /// <summary>
    /// Returns null if a local model must check the memories and none can. The user has to agree before unchecked
    /// memories are sent.
    /// </summary>
    public async Task<IReadOnlyList<Memory>?> FindAsync(string userId, string query, bool allowUnchecked,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        if (await FindCheckedAsync(userId, query, ct) is { } related)
        {
            return related;
        }

        return allowUnchecked ? await FindUncheckedAsync(userId, query, ct) : null;
    }

    private async Task<IReadOnlyList<Memory>?> FindCheckedAsync(string userId, string query, CancellationToken ct)
    {
        // There is no runtime if the user runs their own model server. Then a failed check shows that it is missing.
        var runtime = services.GetService<ModelRuntime>();
        using var lease = runtime is null ? null : await runtime.TryAcquireLoadedAsync(ct);
        if ((runtime is not null && lease is null) ||
            services.GetRequiredService<IMemoryRetriever>() is not RerankingMemoryRetriever retriever)
        {
            return null;
        }

        return GetMemories(await retriever.TrySearchAsync(userId, query, MemoryContextBuilder.MaxMemories, ct));
    }

    private async Task<IReadOnlyList<Memory>> FindUncheckedAsync(string userId, string query, CancellationToken ct)
    {
        if (services.GetService<StrictMemoryRetriever>() is not { } retriever)
        {
            return [];
        }

        try
        {
            return GetMemories(await retriever.SearchAsync(userId, query, MemoryContextBuilder.MaxMemories, ct))!;
        }
        catch (EmbeddingUnavailableException ex)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning("Semantic search unavailable ({ErrorType}). No memories were sent online.",
                ex.InnerException?.GetType().Name);
            return [];
        }
    }

    private static Memory[]? GetMemories(IReadOnlyList<MemorySearchResult>? results) =>
        results?.Select(result => result.Memory).ToArray();
}
