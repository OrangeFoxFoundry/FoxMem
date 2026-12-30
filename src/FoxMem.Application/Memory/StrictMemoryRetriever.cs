using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

/// <summary>
/// Finds memories when no chat model can check which ones are related. Ordinary search returns loosely related memories
/// and relies on that check. This misses some related memories, in return for far fewer unrelated ones.
/// </summary>
public sealed class StrictMemoryRetriever : IMemoryRetriever
{
    // From trying several rules on the benchmark's questions with Nomic Embed Text v1.5. See docs/Benchmark.md.
    private const double CloseSimilarity = 0.66;
    private const double SimilarityWithSharedWord = 0.60;
    private const int CandidateLimit = 100;

    private readonly IMemoryRetriever _keywordRetriever;
    private readonly IMemoryRetriever _semanticRetriever;

    public StrictMemoryRetriever(IMemoryRetriever keywordRetriever, IMemoryRetriever semanticRetriever)
    {
        _keywordRetriever = keywordRetriever;
        _semanticRetriever = semanticRetriever;
    }

    /// <summary>
    /// Throws <see cref="EmbeddingUnavailableException"/> if semantic search is not available, as a shared word alone
    /// says too little.
    /// </summary>
    public async Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
        string userId,
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var similar = await _semanticRetriever.SearchAsync(userId, query, CandidateLimit, cancellationToken);
        var sharesWord = (await _keywordRetriever.SearchAsync(userId, query, CandidateLimit, cancellationToken))
            .Select(result => result.Memory.Id)
            .ToHashSet();

        return similar
            .Where(result => result.Score >= CloseSimilarity ||
                (result.Score >= SimilarityWithSharedWord && sharesWord.Contains(result.Memory.Id)))
            .Take(limit)
            .ToArray();
    }
}
