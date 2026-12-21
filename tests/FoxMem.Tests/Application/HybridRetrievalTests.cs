using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Xunit;
using StoredMemory = FoxMem.Core.Models.Memory;

namespace FoxMem.Tests.Application;

public sealed class HybridRetrievalTests
{
    [Theory]
    [InlineData(1f, 0f, 1.0)]
    [InlineData(0f, 1f, 0.0)]
    [InlineData(-1f, 0f, -1.0)]
    public void Cosine_ReturnsExpectedSimilarity(
        float x,
        float y,
        double expected)
    {
        var result = VectorSimilarity.Cosine(
            [1f, 0f],
            [x, y]);

        Assert.Equal(expected, result, precision: 6);
    }

    [Fact]
    public async Task IndexerAndSemanticSearch_HandleStaleVectors()
    {
        var ct = TestContext.Current.CancellationToken;

        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"foxmem-hybrid-{Guid.NewGuid():N}.db");

        try
        {
            var connectionString =
                $"Data Source={databasePath};" +
                "Pooling=False;Foreign Keys=True";

            var store = new SqliteMemoryStore(
                connectionString);

            var vectorStore = new SqliteVectorStore(
                connectionString);

            var provider = new StubEmbeddingProvider();

            var indexer = new MemoryEmbeddingIndexer(
                store,
                vectorStore,
                provider);

            var retriever = new SemanticMemoryRetriever(
                store,
                vectorStore,
                provider,
                0.60);

            var neovim = CreateMemory(
                "User prefers using Neovim.");

            var gpu = CreateMemory(
                "User owns an AMD graphics card.");

            await store.UpsertAsync(neovim, ct);
            await store.UpsertAsync(gpu, ct);

            // Index the existing memories.
            Assert.Equal(
                (2, 0),
                await indexer.IndexAsync("local", ct));

            // Unchanged memories should not be re-embedded.
            Assert.Equal(
                (0, 0),
                await indexer.IndexAsync("local", ct));

            Assert.Equal(2, provider.DocumentCalls);

            var results = await retriever.SearchAsync(
                "local",
                "Which development environment do I favour?",
                10,
                ct);

            var match = Assert.Single(results);

            Assert.Equal(neovim.Id, match.Memory.Id);
            Assert.Equal(1.0, match.Score, precision: 6);

            // Capture the original embedding.
            var embeddings = await vectorStore.GetAllAsync(
                "local",
                provider.SpaceId,
                ct);

            var oldEmbedding = embeddings.Single(
                embedding => embedding.MemoryId == neovim.Id);

            // Update the memory.
            neovim = neovim with
            {
                Content = "User prefers Visual Studio Code."
            };

            await store.UpsertAsync(neovim, ct);

            // Simulate an outdated indexing operation
            // finishing after the memory was updated.
            await vectorStore.UpsertAsync(oldEmbedding, ct);

            // The stale embedding must not be returned.
            Assert.Empty(await retriever.SearchAsync(
                "local",
                "Which development environment do I favour?",
                10,
                ct));

            // Regenerate the outdated embedding.
            Assert.Equal(
                (1, 0),
                await indexer.IndexAsync("local", ct));

            Assert.Equal(3, provider.DocumentCalls);
        }
        finally
        {
            File.Delete(databasePath);
            File.Delete($"{databasePath}-wal");
            File.Delete($"{databasePath}-shm");
        }
    }

    [Fact]
    public async Task HybridSearch_MergesAndRanksResults()
    {
        var ct = TestContext.Current.CancellationToken;

        var neovim = CreateMemory("Neovim");
        var gpu = CreateMemory("GPU");
        var other = CreateMemory("Other");

        var keyword = new StubRetriever(
        [
            new MemorySearchResult(gpu, 0.0002),
            new MemorySearchResult(neovim, 0.0001)
        ]);

        var semantic = new StubRetriever(
        [
            new MemorySearchResult(neovim, 0.9),
            new MemorySearchResult(other, 0.7)
        ]);

        var hybrid = new HybridMemoryRetriever(
            keyword,
            semantic);

        var results = await hybrid.SearchAsync(
            "local", "test", 10, ct);

        Assert.Equal(
            new[] { neovim.Id, gpu.Id, other.Id },
            results.Select(result => result.Memory.Id));

        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public async Task HybridSearch_FallsBackToKeywordSearch()
    {
        var ct = TestContext.Current.CancellationToken;

        var memory = CreateMemory("Neovim");

        var keyword = new StubRetriever(
        [
            new MemorySearchResult(memory, 0.0001)
        ]);

        var semantic = new StubRetriever(
            [],
            unavailable: true);

        var fallbackCount = 0;

        var hybrid = new HybridMemoryRetriever(
            keyword,
            semantic,
            _ => fallbackCount++);

        var results = await hybrid.SearchAsync(
            "local", "Neovim", 10, ct);

        var result = Assert.Single(results);

        Assert.Equal(memory.Id, result.Memory.Id);
        Assert.Equal(1, fallbackCount);
    }

    private static StoredMemory CreateMemory(string content)
    {
        return new StoredMemory
        {
            UserId = "local",
            Content = content,
            Type = MemoryType.Semantic
        };
    }

    private sealed class StubEmbeddingProvider
        : IEmbeddingProvider
    {
        public string SpaceId => "test-space-v1";

        public int Dimensions => 3;

        public int DocumentCalls { get; private set; }

        public Task<float[]> EmbedAsync(
            string text,
            EmbeddingPurpose purpose,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (purpose == EmbeddingPurpose.Query)
            {
                return Task.FromResult<float[]>(
                    [1f, 0f, 0f]);
            }

            DocumentCalls++;

            return Task.FromResult<float[]>(
                text.Contains(
                    "Neovim",
                    StringComparison.OrdinalIgnoreCase)
                    ? [1f, 0f, 0f]
                    : [0f, 1f, 0f]);
        }
    }

    private sealed class StubRetriever(
        IReadOnlyList<MemorySearchResult> results,
        bool unavailable = false)
        : IMemoryRetriever
    {
        public Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
            string userId,
            string query,
            int limit = 10,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (unavailable)
            {
                throw new EmbeddingUnavailableException(
                    new HttpRequestException());
            }

            return Task.FromResult<
                IReadOnlyList<MemorySearchResult>>(
                    results.Take(limit).ToArray());
        }
    }
}
