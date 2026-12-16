using System.Text.Json;
using Engram.Core.Abstractions;
using Engram.Core.Models;

namespace Engram.Application.Memory;

public sealed class SemanticMemoryRetriever(
    IMemoryStore memoryStore,
    IVectorStore vectorStore,
    IEmbeddingProvider provider,
    double minimumSimilarity)
    : IMemoryRetriever
{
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

        var embeddings = await vectorStore.GetAllAsync(
            userId,
            provider.SpaceId,
            cancellationToken);

        if (embeddings.Count == 0)
            return [];

        float[] queryVector;

        try
        {
            queryVector = await provider.EmbedAsync(
                query,
                EmbeddingPurpose.Query,
                cancellationToken);

            if (queryVector.Length != provider.Dimensions)
            {
                throw new InvalidDataException(
                    "Unexpected query dimensions.");
            }
        }
        catch (Exception exception)
            when (!cancellationToken.IsCancellationRequested &&
                exception is (
                    HttpRequestException or
                    OperationCanceledException or
                    JsonException or
                    InvalidDataException or
                    KeyNotFoundException or
                    InvalidOperationException or
                    FormatException or
                    OverflowException))
        {
            throw new EmbeddingUnavailableException(exception);
        }

        var memories = await memoryStore.GetAllAsync(
            userId,
            cancellationToken);

        var memoryLookup = memories.ToDictionary(
            memory => memory.Id);

        var results = new List<MemorySearchResult>();

        var now = DateTimeOffset.UtcNow;

        foreach (var embedding in embeddings)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (embedding.Dimensions != provider.Dimensions)
                continue;

            if (!memoryLookup.TryGetValue(
                    embedding.MemoryId, out var memory))
            {
                continue;
            }

            if (memory.IsExpired(now))
                continue;

            var currentHash =
                MemoryEmbeddingTextBuilder.ComputeHash(memory);

            if (embedding.ContentHash != currentHash)
                continue;

            var similarity = VectorSimilarity.Cosine(
                queryVector,
                embedding.Vector);

            if (similarity < minimumSimilarity)
                continue;

            results.Add(new MemorySearchResult(
                memory,
                similarity));
        }

        return results
            .OrderByDescending(result => result.Score)
            .ThenByDescending(result => result.Memory.IsPinned)
            .ThenByDescending(result => result.Memory.Importance)
            .ThenByDescending(result => result.Memory.UpdatedAt)
            .ThenBy(result => result.Memory.Id)
            .Take(limit)
            .ToArray();
    }
}