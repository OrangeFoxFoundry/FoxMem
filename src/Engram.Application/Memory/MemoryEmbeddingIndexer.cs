using System.Net;
using Engram.Core.Abstractions;
using Engram.Core.Models;

namespace Engram.Application.Memory;

public sealed class MemoryEmbeddingIndexer(
    IMemoryStore memoryStore,
    IVectorStore vectorStore,
    IEmbeddingProvider provider)
{
    public async Task<(int Indexed, int Rejected)> IndexAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var memories = await memoryStore.GetAllAsync(
            userId, cancellationToken);

        var embeddings = await vectorStore.GetAllAsync(
            userId,
            provider.SpaceId,
            cancellationToken);

        var existing = embeddings.ToDictionary(
            embedding => embedding.MemoryId);

        var indexed = 0;
        var rejected = 0;

        foreach (var memory in memories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (memory.IsExpired(DateTimeOffset.UtcNow))
                continue;

            var hash =
                MemoryEmbeddingTextBuilder.ComputeHash(memory);

            if (existing.TryGetValue(
                    memory.Id, out var embedding) &&
                embedding.ContentHash == hash &&
                embedding.Dimensions == provider.Dimensions)
            {
                continue;
            }

            var text =
                MemoryEmbeddingTextBuilder.Build(memory);

            float[] vector;

            try
            {
                vector = await provider.EmbedAsync(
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

            if (vector.Length != provider.Dimensions)
            {
                throw new InvalidDataException(
                    "Unexpected embedding dimensions.");
            }

            // Check that the memory hasn't changed while
            // the embedding provider was processing it.
            var current = await memoryStore.GetAsync(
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
                provider.SpaceId,
                hash,
                vector);

            if (await vectorStore.UpsertAsync(
                    newEmbedding, cancellationToken))
            {
                indexed++;
            }
        }

        return (indexed, rejected);
    }
}