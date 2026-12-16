using System.Text.Json;
using Engram.Core.Abstractions;
using Engram.Core.Models;

namespace Engram.Application.Memory;

public sealed class RerankingMemoryRetriever(
    IMemoryRetriever inner,
    IMemoryReranker reranker,
    Action<Exception>? onFailure = null,
    int candidateLimit = 10) : IMemoryRetriever
{
    public async Task<IReadOnlyList<MemorySearchResult>>
        SearchAsync(
            string userId,
            string query,
            int limit = 10,
            CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        limit = Math.Clamp(limit, 1, 100);

        var candidates = await inner.SearchAsync(
            userId,
            query,
            Math.Clamp(candidateLimit, 1, 20),
            cancellationToken);

        if (candidates.Count == 0)
            return [];

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            var selected = await reranker.RerankAsync(
                query,
                candidates,
                timeout.Token);

            cancellationToken.ThrowIfCancellationRequested();

            var selectedIds = selected
                .Select(result => result.Memory.Id)
                .ToHashSet();

            var now = DateTimeOffset.UtcNow;

            return candidates
                .Where(result =>
                    selectedIds.Contains(result.Memory.Id) &&
                    !result.Memory.IsExpired(now))
                .Take(limit)
                .ToArray();
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            onFailure?.Invoke(exception);
            return [];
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

            onFailure?.Invoke(exception);
            return [];
        }
    }
}