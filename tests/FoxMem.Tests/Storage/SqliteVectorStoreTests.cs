using FoxMem.Application.Memory;
using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Xunit;
using StoredMemory = FoxMem.Core.Models.Memory;

namespace FoxMem.Tests.Storage;

public sealed class SqliteVectorStoreTests
{
    [Fact]
    public async Task Embeddings_PersistAndInvalidate()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"foxmem-vector-{Guid.NewGuid():N}.db");

        var ct = TestContext.Current.CancellationToken;

        try
        {
            var connectionString =
                $"Data Source={databasePath};" +
                "Pooling=False;Foreign Keys=True";

            var memoryStore =
                new SqliteMemoryStore(connectionString);

            var vectorStore =
                new SqliteVectorStore(connectionString);

            var memory = new StoredMemory
            {
                UserId = "local",
                Content = "User prefers using Neovim.",
                Subject = "preferences.editor",
                Type = MemoryType.Semantic,
                Tags = ["programming", "editor", "ide"]
            };

            await memoryStore.UpsertAsync(memory, ct);

            var embedding = new MemoryEmbedding(
                memory.UserId,
                memory.Id,
                "test-space-v1",
                MemoryEmbeddingTextBuilder.ComputeHash(memory),
                [0.1f, 0.2f, 0.3f]);

            Assert.True(
                await vectorStore.UpsertAsync(embedding, ct));

            // Verify persistence through a new store instance.
            vectorStore =
                new SqliteVectorStore(connectionString);

            var results = await vectorStore.GetAllAsync(
                "local", "test-space-v1", ct);

            var stored = Assert.Single(results);

            Assert.Equal(embedding.MemoryId, stored.MemoryId);
            Assert.Equal(embedding.ContentHash, stored.ContentHash);
            Assert.Equal(embedding.Vector, stored.Vector);

            // Verify user isolation.
            Assert.Empty(await vectorStore.GetAllAsync(
                "another-user", "test-space-v1", ct));

            // Verify embedding space isolation.
            Assert.Empty(await vectorStore.GetAllAsync(
                "local", "test-space-v2", ct));

            // Metadata unrelated to embeddings must not
            // invalidate the vector.
            memory = memory with
            {
                IsPinned = true
            };

            await memoryStore.UpsertAsync(memory, ct);

            Assert.Single(await vectorStore.GetAllAsync(
                "local", "test-space-v1", ct));

            // Changing memory content invalidates the vector.
            memory = memory with
            {
                Content = "User prefers Visual Studio Code."
            };

            await memoryStore.UpsertAsync(memory, ct);

            Assert.Empty(await vectorStore.GetAllAsync(
                "local", "test-space-v1", ct));

            // Recreate the embedding.
            embedding = embedding with
            {
                ContentHash =
                    MemoryEmbeddingTextBuilder.ComputeHash(memory),

                Vector = [0.4f, 0.5f, 0.6f]
            };

            Assert.True(
                await vectorStore.UpsertAsync(embedding, ct));

            // Deleting the memory also deletes the embedding.
            Assert.True(await memoryStore.DeleteAsync(
                memory.UserId, memory.Id, ct));

            Assert.Empty(await vectorStore.GetAllAsync(
                "local", "test-space-v1", ct));

            // A deleted memory cannot receive an embedding.
            Assert.False(
                await vectorStore.UpsertAsync(embedding, ct));
        }
        finally
        {
            File.Delete(databasePath);
            File.Delete($"{databasePath}-wal");
            File.Delete($"{databasePath}-shm");
        }
    }

    [Fact]
    public void EmbeddingHash_ChangesWithRelevantContent()
    {
        var memory = new StoredMemory
        {
            UserId = "local",
            Content = "User prefers using Neovim.",
            Subject = "preferences.editor",
            Type = MemoryType.Semantic,
            Tags = ["editor", "programming"]
        };

        var original =
            MemoryEmbeddingTextBuilder.ComputeHash(memory);

        var pinned =
            MemoryEmbeddingTextBuilder.ComputeHash(
                memory with { IsPinned = true });

        var changed =
            MemoryEmbeddingTextBuilder.ComputeHash(
                memory with { Content = "User prefers VS Code." });

        var changedTags =
            MemoryEmbeddingTextBuilder.ComputeHash(
                memory with { Tags = ["editor", "ide"] });

        Assert.Equal(original, pinned);
        Assert.NotEqual(original, changed);
        Assert.NotEqual(original, changedTags);
    }
}
