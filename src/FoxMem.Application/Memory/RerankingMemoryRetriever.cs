using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class RerankingMemoryRetriever : IMemoryRetriever
{
    private readonly IMemoryRetriever _inner;
    private readonly IMemoryReranker _reranker;
    private readonly Action<Exception>? _onFailure;
    private readonly int _candidateLimit;

    public RerankingMemoryRetriever(
        IMemoryRetriever inner,
        IMemoryReranker reranker,
        Action<Exception>? onFailure = null,
        int candidateLimit = 10)
    {
        _inner = inner;
        _reranker = reranker;
        _onFailure = onFailure;
        _candidateLimit = candidateLimit;
    }

    public async Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
        string userId,
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
        => await TrySearchAsync(userId, query, limit, cancellationToken) ?? [];

    /// <summary>Returns null if the model could not check the memories, and an empty list if none are related.</summary>
    public async Task<IReadOnlyList<MemorySearchResult>?> TrySearchAsync(
        string userId,
        string query,
        int limit,
        CancellationToken cancellationToken)
    {
        var candidates = await _inner.SearchAsync(userId, query, _candidateLimit, cancellationToken);

        if (candidates.Count == 0)
        {
            return [];
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            var selected = await _reranker.RerankAsync(query, candidates, timeout.Token);

            var selectedIds = selected
                .Select(result => result.Memory.Id)
                .ToHashSet();

            var now = DateTimeOffset.UtcNow;

            return candidates
                .Where(result => selectedIds.Contains(result.Memory.Id) && !result.Memory.IsExpired(now))
                .Take(limit)
                .ToArray();
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            _onFailure?.Invoke(exception);
            return null;
        }
        catch (Exception exception)
            when (exception is
                HttpRequestException or
                JsonException or
                InvalidDataException or
                IOException or
                InvalidOperationException or
                KeyNotFoundException or
                FormatException or
                OverflowException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _onFailure?.Invoke(exception);
            return null;
        }
    }
}
