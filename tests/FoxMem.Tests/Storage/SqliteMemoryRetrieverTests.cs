using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Xunit;

namespace FoxMem.Tests.Storage;

public sealed class SqliteMemoryRetrieverTests : IDisposable
{
    private readonly string _databasePath;
    private readonly SqliteMemoryStore _store;

    public SqliteMemoryRetrieverTests()
    {
        _databasePath = Path.Combine(
            Path.GetTempPath(),
            $"foxmem-{Guid.NewGuid():N}.db");

        _store = new SqliteMemoryStore(
            $"Data Source={_databasePath};Pooling=False");
    }

    private static Memory CreateMemory(
        string content,
        string userId = "user-1")
    {
        return new Memory
        {
            UserId = userId,
            Content = content,
            Type = MemoryType.Semantic
        };
    }

    [Fact]
    public async Task SearchAsync_ReturnsRelevantMemories()
    {
        var gpu = CreateMemory(
            "User owns an AMD Radeon GPU.");

        var motorcycle = CreateMemory(
            "User owns a Honda motorcycle.");

        await _store.UpsertAsync(gpu, TestContext.Current.CancellationToken);
        await _store.UpsertAsync(motorcycle, TestContext.Current.CancellationToken);

        var results = await _store.SearchAsync("user-1", "What GPU do I own?", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.Equal(gpu.Id, results[0].Memory.Id);
        Assert.True(results[0].Score > 0);
    }

    [Fact]
    public async Task SearchAsync_RespectsUserIsolation()
    {
        await _store.UpsertAsync(CreateMemory("AMD Radeon GPU", "user-1"), TestContext.Current.CancellationToken);

        await _store.UpsertAsync(CreateMemory("NVIDIA GPU", "user-2"), TestContext.Current.CancellationToken);

        var results = await _store.SearchAsync("user-1", "GPU", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.Equal("user-1", results[0].Memory.UserId);
    }

    [Fact]
    public async Task SearchAsync_ExcludesExpiredMemories()
    {
        var memory = CreateMemory("AMD Radeon GPU") with
        {
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1)
        };

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var results = await _store.SearchAsync("user-1", "GPU", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_ReflectsMemoryUpdates()
    {
        var memory = CreateMemory("AMD Radeon GPU");

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        await _store.UpsertAsync(memory with
        {
            Content = "NVIDIA GeForce GPU"
        }, TestContext.Current.CancellationToken);

        var oldResults = await _store.SearchAsync("user-1", "Radeon", cancellationToken: TestContext.Current.CancellationToken);

        var newResults = await _store.SearchAsync("user-1", "GeForce", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(oldResults);
        Assert.Single(newResults);
    }

    [Fact]
    public async Task SearchAsync_ReflectsMemoryDeletion()
    {
        var memory = CreateMemory("AMD Radeon GPU");

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        await _store.DeleteAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        var results = await _store.SearchAsync("user-1", "GPU", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_RespectsResultLimit()
    {
        for (var i = 0; i < 5; i++)
        {
            await _store.UpsertAsync(CreateMemory($"GPU memory {i}"), TestContext.Current.CancellationToken);
        }

        var results = await _store.SearchAsync("user-1", "GPU", limit: 2, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("?!")]
    public async Task SearchAsync_HandlesEmptyQueries(
        string query)
    {
        var results = await _store.SearchAsync("user-1", query, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_MatchesTags()
    {
        var memory = CreateMemory(
            "User owns an RTX 4070.") with
        {
            Tags = ["graphics", "hardware", "gpu"]
        };

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var results = await _store.SearchAsync("user-1", "GPU", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.Equal(memory.Id, results[0].Memory.Id);
    }

    public void Dispose()
    {
        File.Delete(_databasePath);
        File.Delete($"{_databasePath}-wal");
        File.Delete($"{_databasePath}-shm");
    }
}
