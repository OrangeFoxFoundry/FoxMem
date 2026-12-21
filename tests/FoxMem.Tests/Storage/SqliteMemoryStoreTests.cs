using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Xunit;

namespace FoxMem.Tests.Storage;

public sealed class SqliteMemoryStoreTests : IDisposable
{
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly SqliteMemoryStore _store;

    public SqliteMemoryStoreTests()
    {
        _databasePath = Path.Combine(
            Path.GetTempPath(),
            $"foxmem-{Guid.NewGuid():N}.db");

        _connectionString =
            $"Data Source={_databasePath};Pooling=False";

        _store = new SqliteMemoryStore(_connectionString);
    }

    private static Memory CreateMemory(
        string userId = "user-1")
    {
        return new Memory
        {
            UserId = userId,
            Content = "User owns an NVIDIA GeForce RTX 4070.",
            Type = MemoryType.Semantic,
            Subject = "computer.gpu",
            Tags = ["hardware", "gpu", "computer"],
            Importance = 0.8
        };
    }

    [Fact]
    public async Task UpsertAsync_StoresMemory()
    {
        var memory = CreateMemory();

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var result = await _store.GetAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(memory.Id, result.Id);
        Assert.Equal(memory.Content, result.Content);
        Assert.Equal(memory.Subject, result.Subject);
        Assert.Equal(memory.Tags, result.Tags);
        Assert.Equal(memory.Importance, result.Importance);
    }

    [Fact]
    public async Task Memories_PersistAcrossStoreInstances()
    {
        var memory = CreateMemory();

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var reopenedStore =
            new SqliteMemoryStore(_connectionString);

        var result = await reopenedStore.GetAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(memory.Content, result.Content);
    }

    [Fact]
    public async Task UpsertAsync_UpdatesExistingMemory()
    {
        var memory = CreateMemory();

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var updatedMemory = memory with
        {
            Content = "User has upgraded their graphics card.",
            UpdatedAt = memory.UpdatedAt.AddMinutes(1)
        };

        await _store.UpsertAsync(updatedMemory, TestContext.Current.CancellationToken);

        var result = await _store.GetAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(updatedMemory.Content, result.Content);
        Assert.Equal(memory.CreatedAt, result.CreatedAt);
        Assert.Equal(updatedMemory.UpdatedAt, result.UpdatedAt);

        var memories = await _store.GetAllAsync(memory.UserId, TestContext.Current.CancellationToken);

        Assert.Single(memories);
    }

    [Fact]
    public async Task DeleteAsync_RemovesMemory()
    {
        var memory = CreateMemory();

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var deleted = await _store.DeleteAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        var result = await _store.GetAsync(memory.UserId, memory.Id, TestContext.Current.CancellationToken);

        Assert.True(deleted);
        Assert.Null(result);
    }

    [Fact]
    public async Task GetAsync_CannotRetrieveAnotherUsersMemory()
    {
        var memory = CreateMemory("user-1");

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var result = await _store.GetAsync("user-2", memory.Id, TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAllAsync_OnlyReturnsUsersMemories()
    {
        await _store.UpsertAsync(CreateMemory("user-1"), TestContext.Current.CancellationToken);
        await _store.UpsertAsync(CreateMemory("user-1"), TestContext.Current.CancellationToken);
        await _store.UpsertAsync(CreateMemory("user-2"), TestContext.Current.CancellationToken);

        var results = await _store.GetAllAsync("user-1", TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);

        Assert.All(results, memory =>
            Assert.Equal("user-1", memory.UserId));
    }

    [Fact]
    public async Task DeleteAsync_CannotDeleteAnotherUsersMemory()
    {
        var memory = CreateMemory("user-1");

        await _store.UpsertAsync(memory, TestContext.Current.CancellationToken);

        var deleted = await _store.DeleteAsync("user-2", memory.Id, TestContext.Current.CancellationToken);

        Assert.False(deleted);

        var result = await _store.GetAsync("user-1", memory.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    public void Dispose()
    {
        File.Delete(_databasePath);
        File.Delete($"{_databasePath}-wal");
        File.Delete($"{_databasePath}-shm");
    }
}
