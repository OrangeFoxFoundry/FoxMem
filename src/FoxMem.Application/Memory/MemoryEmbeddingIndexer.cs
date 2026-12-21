using System.Net;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class MemoryEmbeddingIndexer
{
    private readonly IMemoryStore _memoryStore;
    private readonly IVectorStore _vectorStore;
    private readonly IEmbeddingProvider _provider;

    public MemoryEmbeddingIndexer(IMemoryStore memoryStore, IVectorStore vectorStore, IEmbeddingProvider provider)
    {
        _memoryStore = memoryStore;
        _vectorStore = vectorStore;
        _provider = provider;
    }

    public async Task<(int Indexed, int Rejected)> IndexAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var memories = await _memoryStore.GetAllAsync(
            userId, cancellationToken);

        var embeddings = await _vectorStore.GetAllAsync(
            userId,
            _provider.SpaceId,
            cancellationToken);

        var existing = embeddings.ToDictionary(
            embedding => embedding.MemoryId);

        var indexed = 0;
        var rejected = 0;

        foreach (var memory in memories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (memory.IsExpired(DateTimeOffset.UtcNow))
            {
                continue;
            }

            var hash =
                MemoryEmbeddingTextBuilder.ComputeHash(memory);

            if (existing.TryGetValue(
                    memory.Id, out var embedding) &&
                embedding.ContentHash == hash &&
                embedding.Dimensions == _provider.Dimensions)
            {
                continue;
            }

            var text =
                MemoryEmbeddingTextBuilder.Build(memory);

            float[] vector;

            try
            {
                vector = await _provider.EmbedAsync(
                    text,
                    EmbeddingPurpose.Document,
                    cancellationToken);
            }
            catch (HttpRequestException exception)
                when (exception.StatusCode is
                    HttpStatusCode.BadRequest or
                    HttpStatusCode.RequestEntityTooLarge or
                    HttpStatusCode.UnprocessableEntity)
            {
                // A particular document was rejected.
                // Continue indexing the remaining memories.
                rejected++;
                continue;
            }

            if (vector.Length != _provider.Dimensions)
            {
                throw new InvalidDataException(
                    "Unexpected embedding dimensions.");
            }

            // Check that the memory hasn't changed while
            // the embedding provider was processing it.
            var current = await _memoryStore.GetAsync(
                userId,
                memory.Id,
                cancellationToken);

            if (current is null ||
                current.IsExpired(DateTimeOffset.UtcNow) ||
                MemoryEmbeddingTextBuilder.ComputeHash(current)
                    != hash)
            {
                continue;
            }

            var newEmbedding = new MemoryEmbedding(
                userId,
                memory.Id,
                _provider.SpaceId,
                hash,
                vector);

            if (await _vectorStore.UpsertAsync(
                    newEmbedding, cancellationToken))
            {
                indexed++;
            }
        }

        return (indexed, rejected);
    }
}
