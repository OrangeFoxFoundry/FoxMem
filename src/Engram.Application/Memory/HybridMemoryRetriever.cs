using Engram.Core.Abstractions;
using Engram.Core.Models;

namespace Engram.Application.Memory;

public sealed class HybridMemoryRetriever(
    IMemoryRetriever keywordRetriever,
    IMemoryRetriever semanticRetriever,
    Action<EmbeddingUnavailableException>? onFallback = null)
    : IMemoryRetriever
{
    private const int RankConstant = 60;

    public async Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
        string userId,
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);

        if (string.IsNullOrWhiteSpace(query))
            return [];

        var candidateLimit = Math.Min(
            100,
            Math.Max(20, limit * 3));

        var keywordResults =
            await keywordRetriever.SearchAsync(
                userId,
                query,
                candidateLimit,
                cancellationToken);

        IReadOnlyList<MemorySearchResult> semanticResults;

        try
        {
            semanticResults =
                await semanticRetriever.SearchAsync(
                    userId,
                    query,
                    candidateLimit,
                    cancellationToken);
        }
        catch (EmbeddingUnavailableException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            onFallback?.Invoke(exception);

            semanticResults = [];
        }

        return Fuse(
            limit,
            keywordResults,
            semanticResults);
    }

    private static IReadOnlyList<MemorySearchResult> Fuse(
        int limit,
        params IReadOnlyList<MemorySearchResult>[] rankings)
    {
        var combined =
            new Dictionary<Guid, MemorySearchResult>();

        foreach (var ranking in rankings)
        {
            var seen = new HashSet<Guid>();

            for (var i = 0; i < ranking.Count; i++)
            {
                var result = ranking[i];

                var id = result.Memory.Id;

                if (!seen.Add(id))
                    continue;

                var contribution =
                    1.0 / (RankConstant + i + 1);

                if (combined.TryGetValue(id, out var existing))
                {
                    combined[id] = result with
                    {
                        Score = existing.Score + contribution
                    };
                }
                else
                {
                    combined[id] = result with
                    {
                        Score = contribution
                    };
                }
            }
        }

        var now = DateTimeOffset.UtcNow;

        return combined.Values
            .Where(result => !result.Memory.IsExpired(now))
            .OrderByDescending(result => result.Score)
            .ThenByDescending(result => result.Memory.IsPinned)
            .ThenByDescending(result => result.Memory.Importance)
            .ThenByDescending(result => result.Memory.UpdatedAt)
            .ThenBy(result => result.Memory.Id)
            .Take(limit)
            .ToArray();
    }
}