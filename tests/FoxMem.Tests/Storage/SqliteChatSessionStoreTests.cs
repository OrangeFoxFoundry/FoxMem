using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace FoxMem.Tests.Storage;

public sealed class SqliteChatSessionStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"foxmem-chat-{Guid.NewGuid():N}.db");
    private string ConnectionString => $"Data Source={_path};Pooling=False";

    [Fact]
    public async Task ConversationAndMessagesPersistAcrossInstances()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var session = await store.CreateAsync("local", "test-model", ct);
        var user = await store.AppendAsync("local", session.Id, 0, "user", "I prefer Neovim.", false, ct);
        var reply = await store.AppendAsync("local", session.Id, 1, "assistant", "Noted.", false, ct);
        Assert.Equal(ChatAppendStatus.Added, user.Status);
        Assert.Equal(ChatAppendStatus.Added, reply.Status);

        var reopened = new SqliteChatSessionStore(ConnectionString);
        var detail = await reopened.GetAsync("local", session.Id, ct);
        Assert.NotNull(detail);
        Assert.Equal("I prefer Neovim.", detail.Session.Title);
        Assert.Equal("test-model", detail.Session.Model);
        Assert.Equal(2, detail.Messages.Count);
        Assert.Equal("user", detail.Messages[0].Role);
        Assert.Equal("Noted.", detail.Messages[1].Content);
        Assert.Equal(2, detail.Messages[1].Sequence);
    }

    [Fact]
    public async Task OwnershipAndStaleWritesAreEnforced()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var session = await store.CreateAsync("owner", "model", ct);
        Assert.Empty(await store.ListAsync("other", ct));
        Assert.Null(await store.GetAsync("other", session.Id, ct));
        Assert.False(await store.RenameAsync("other", session.Id, "not mine", ct));
        Assert.False(await store.DeleteAsync("other", session.Id, ct));
        Assert.Equal(ChatAppendStatus.NotFound,
            (await store.AppendAsync("other", session.Id, 0, "user", "unauthorised", false, ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 0, "assistant", "invalid order", false, ct)).Status);
        Assert.Equal(ChatAppendStatus.Added,
            (await store.AppendAsync("owner", session.Id, 0, "user", "hello", false, ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 0, "user", "stale", false, ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 1, "user", "wrong role", false, ct)).Status);
        Assert.Equal(ChatAppendStatus.Added,
            (await store.AppendAsync("owner", session.Id, 1, "assistant", "partial", true, ct)).Status);
        var detail = await store.GetAsync("owner", session.Id, ct);
        Assert.NotNull(detail);
        Assert.True(detail.Messages[1].IsPartial);
    }

    [Fact]
    public async Task RenameAndDeleteDoNotChangeLongTermMemories()
    {
        var ct = TestContext.Current.CancellationToken;
        var memories = new SqliteMemoryStore(ConnectionString);
        var memory = new Memory
        {
            UserId = "local",
            Content = "User prefers Neovim.",
            Type = MemoryType.Semantic
        };
        await memories.UpsertAsync(memory, ct);
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("local", "model", ct);
        await store.AppendAsync("local", chat.Id, 0, "user", "hello", false, ct);
        Assert.True(await store.RenameAsync("local", chat.Id, "Renamed", ct));
        Assert.Equal("Renamed", (await store.GetAsync("local", chat.Id, ct))!.Session.Title);
        Assert.True(await store.DeleteAsync("local", chat.Id, ct));
        Assert.Empty(await store.ListAsync("local", ct));
        Assert.NotNull(await memories.GetAsync("local", memory.Id, ct));

        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM chat_messages;";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public async Task VersionFiveDatabaseMigratesWithoutLosingMemories()
    {
        var ct = TestContext.Current.CancellationToken;
        var memoryStore = new SqliteMemoryStore(ConnectionString);
        var memory = new Memory { UserId = "local", Content = "Keep me", Type = MemoryType.Semantic };
        await memoryStore.UpsertAsync(memory, ct);
        // Simulate the previous schema by removing only version 6 additions.
        using (var connection = new SqliteConnection(ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE chat_messages; DROP TABLE chat_sessions; PRAGMA user_version = 5;";
            command.ExecuteNonQuery();
        }

        var chatStore = new SqliteChatSessionStore(ConnectionString);
        Assert.Empty(await chatStore.ListAsync("local", ct));
        Assert.NotNull(await memoryStore.GetAsync("local", memory.Id, ct));
        await chatStore.CreateAsync("local", "model", ct);
        Assert.Single(await chatStore.ListAsync("local", ct));
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            if (File.Exists(_path + suffix))
            {
                File.Delete(_path + suffix);
            }
        }

        File.Delete(Path.ChangeExtension(_path, "before-update.foxmem"));
    }
}
