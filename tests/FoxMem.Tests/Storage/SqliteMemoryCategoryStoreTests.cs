using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace FoxMem.Tests.Storage;

public sealed class SqliteMemoryCategoryStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"foxmem-categories-{Guid.NewGuid():N}.db");
    private readonly SqliteMemoryStore _memories;
    private readonly SqliteMemoryCategoryStore _store;

    public SqliteMemoryCategoryStoreTests()
    {
        _memories = new SqliteMemoryStore(ConnectionString);
        _store = new SqliteMemoryCategoryStore(ConnectionString);
    }

    private string ConnectionString =>
        new SqliteConnectionStringBuilder { DataSource = _path, ForeignKeys = true, Pooling = false }.ToString();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyCategoriesChangeAndUndoPutsThemBack()
    {
        var before = await AddAsync("I ride a Tiger 900");

        Assert.Equal([before.Id], await _store.ApplyAsync("local", Guid.NewGuid(), [Change(before, "vehicles.bike")], Ct));

        var after = (await _memories.GetAsync("local", before.Id, Ct))!;
        Assert.Equal("vehicles.bike", after.Subject);
        Assert.Equal(MemoryType.Procedural, after.Type);
        Assert.Equal(["motorbike"], after.Tags);
        Assert.Equal((before.Content, before.CreatedAt, before.UpdatedAt, before.IsPinned, before.Importance),
            (after.Content, after.CreatedAt, after.UpdatedAt, after.IsPinned, after.Importance));
        // The new tag is searchable straight away.
        Assert.Single(await _memories.SearchAsync("local", "motorbike", cancellationToken: Ct));

        Assert.Equal(1, (await _store.GetUndoAsync("local", Ct))!.Count);
        Assert.Equal(1, await _store.UndoAsync("local", Ct));
        var undone = (await _memories.GetAsync("local", before.Id, Ct))!;
        Assert.Null(undone.Subject);
        Assert.Equal(MemoryType.Semantic, undone.Type);
        Assert.Empty(undone.Tags);
        Assert.Empty(await _memories.SearchAsync("local", "motorbike", cancellationToken: Ct));
        Assert.Null(await _store.GetUndoAsync("local", Ct));
        Assert.Equal(0, await _store.UndoAsync("local", Ct));
    }

    [Fact]
    public async Task ARunIsUndoneTogetherAndANewRunReplacesIt()
    {
        var first = await AddAsync("One");
        var second = await AddAsync("Two");
        var run = Guid.NewGuid();
        await _store.ApplyAsync("local", run, [Change(first, "a.one")], Ct);
        await _store.ApplyAsync("local", run, [Change(second, "a.two")], Ct);
        // Changing one again in the same run must still go back to the start of the run.
        await _store.ApplyAsync("local", run, [Change(first, "a.three")], Ct);
        Assert.Equal(2, await _store.UndoAsync("local", Ct));
        Assert.All(await _memories.GetAllAsync("local", Ct), memory => Assert.Null(memory.Subject));

        await _store.ApplyAsync("local", Guid.NewGuid(), [Change(first, "a.one"), Change(second, "a.two")], Ct);
        await _store.ApplyAsync("local", Guid.NewGuid(), [Change(first, "b.one")], Ct);
        Assert.Equal(1, await _store.UndoAsync("local", Ct));
        Assert.Equal("a.one", (await _memories.GetAsync("local", first.Id, Ct))!.Subject);
        Assert.Equal("a.two", (await _memories.GetAsync("local", second.Id, Ct))!.Subject);
    }

    [Fact]
    public async Task LaterEditsAreNeverOverwritten()
    {
        var edited = await AddAsync("Edited before it is applied");
        await _memories.UpsertAsync(edited with { UpdatedAt = edited.UpdatedAt.AddSeconds(1) }, Ct);
        Assert.Empty(await _store.ApplyAsync("local", Guid.NewGuid(), [Change(edited, "a.b")], Ct));
        Assert.Null(await _store.GetUndoAsync("local", Ct));

        var kept = await AddAsync("Categories changed by hand after they were applied");
        var other = await AddAsync("Text changed after it was applied");
        await _store.ApplyAsync("local", Guid.NewGuid(), [Change(kept, "a.b"), Change(other, "a.c")], Ct);
        await _memories.UpsertAsync((await _memories.GetAsync("local", kept.Id, Ct))! with { Subject = "mine" }, Ct);
        await _memories.UpsertAsync((await _memories.GetAsync("local", other.Id, Ct))! with { Content = "New" }, Ct);

        Assert.Equal(1, (await _store.GetUndoAsync("local", Ct))!.Count);
        Assert.Equal(1, await _store.UndoAsync("local", Ct));
        Assert.Equal("mine", (await _memories.GetAsync("local", kept.Id, Ct))!.Subject);
        var restored = (await _memories.GetAsync("local", other.Id, Ct))!;
        Assert.Equal((null, "New"), (restored.Subject, restored.Content));
    }

    [Fact]
    public async Task DeletedAndOtherUsersMemoriesAreLeftOut()
    {
        var memory = await AddAsync("One");
        Assert.Empty(await _store.ApplyAsync("someone", Guid.NewGuid(), [Change(memory, "a.b")], Ct));
        await _store.ApplyAsync("local", Guid.NewGuid(), [Change(memory, "a.b")], Ct);
        Assert.Null(await _store.GetUndoAsync("someone", Ct));
        await _memories.DeleteAsync("local", memory.Id, Ct);

        Assert.Null(await _store.GetUndoAsync("local", Ct));
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM memory_category_undo;";
        Assert.Equal(0L, command.ExecuteScalar());
        Assert.Empty(await _store.ApplyAsync("local", Guid.NewGuid(), [Change(memory, "a.b")], Ct));
    }

    [Fact]
    public async Task VersionTenDatabaseMigratesWithoutLosingMemories()
    {
        var memory = await AddAsync("Keep me");
        using (var connection = new SqliteConnection(ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE memory_category_undo; PRAGMA user_version = 10;";
            command.ExecuteNonQuery();
        }

        _ = new SqliteMemoryStore(ConnectionString);
        Assert.Equal([memory.Id], await _store.ApplyAsync("local", Guid.NewGuid(), [Change(memory, "a.b")], Ct));
        Assert.True(File.Exists(Path.ChangeExtension(_path, "before-update.foxmem")));
    }

    private static MemoryCategoryChange Change(Memory memory, string subject) =>
        new(memory.Id, memory.UpdatedAt, new MemoryCategories(MemoryType.Procedural, subject, ["motorbike"]));

    private async Task<Memory> AddAsync(string content)
    {
        var memory = new Memory { UserId = "local", Content = content, Type = MemoryType.Semantic, IsPinned = true };
        await _memories.UpsertAsync(memory, Ct);
        return memory;
    }

    public void Dispose()
    {
        foreach (var path in new[] { _path, _path + "-wal", _path + "-shm",
            Path.ChangeExtension(_path, "before-update.foxmem") })
        {
            File.Delete(path);
        }
    }
}
