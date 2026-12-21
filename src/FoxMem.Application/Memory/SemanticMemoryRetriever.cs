using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class SemanticMemoryRetriever : IMemoryRetriever
{
    private readonly IMemoryStore _memoryStore;
    private readonly IVectorStore _vectorStore;
    private readonly IEmbeddingProvider _provider;
    private readonly double _minimumSimilarity;

    public SemanticMemoryRetriever(
        IMemoryStore memoryStore,
        IVectorStore vectorStore,
        IEmbeddingProvider provider,
        double minimumSimilarity)
    {
        _memoryStore = memoryStore;
        _vectorStore = vectorStore;
        _provider = provider;
        _minimumSimilarity = minimumSimilarity;
    }

    public async Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
        string userId,
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);

        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var embeddings = await _vectorStore.GetAllAsync(
            userId,
            _provider.SpaceId,
            cancellationToken);

        if (embeddings.Count == 0)
        {
            return [];
        }

        float[] queryVector;

        try
        {
            queryVector = await _provider.EmbedAsync(
                query,
                EmbeddingPurpose.Query,
                cancellationToken);

            if (queryVector.Length != _provider.Dimensions)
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

        var memories = await _memoryStore.GetAllAsync(
            userId,
            cancellationToken);

        var memoryLookup = memories.ToDictionary(
            memory => memory.Id);

        var results = new List<MemorySearchResult>();

        var now = DateTimeOffset.UtcNow;

        foreach (var embedding in embeddings)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (embedding.Dimensions != _provider.Dimensions)
            {
                continue;
            }

            if (!memoryLookup.TryGetValue(
                    embedding.MemoryId, out var memory))
            {
                continue;
            }

            if (memory.IsExpired(now))
            {
                continue;
            }

            var currentHash =
                MemoryEmbeddingTextBuilder.ComputeHash(memory);

            if (embedding.ContentHash != currentHash)
            {
                continue;
            }

            var similarity = VectorSimilarity.Cosine(
                queryVector,
                embedding.Vector);

            if (similarity < _minimumSimilarity)
            {
                continue;
            }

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
