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
        var user = await store.AppendAsync("local", session.Id, 0, "user", "I prefer Neovim.", false, ct: ct);
        var reply = await store.AppendAsync("local", session.Id, 1, "assistant", "Noted.", false, ct: ct);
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
            (await store.AppendAsync("other", session.Id, 0, "user", "unauthorised", false, ct: ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 0, "assistant", "invalid order", false, ct: ct)).Status);
        Assert.Equal(ChatAppendStatus.Added,
            (await store.AppendAsync("owner", session.Id, 0, "user", "hello", false, ct: ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 0, "user", "stale", false, ct: ct)).Status);
        Assert.Equal(ChatAppendStatus.Conflict,
            (await store.AppendAsync("owner", session.Id, 1, "user", "wrong role", false, ct: ct)).Status);
        Assert.Equal(ChatAppendStatus.Added,
            (await store.AppendAsync("owner", session.Id, 1, "assistant", "partial", true, ct: ct)).Status);
        var detail = await store.GetAsync("owner", session.Id, ct);
        Assert.NotNull(detail);
        Assert.True(detail.Messages[1].IsPartial);
    }

    [Fact]
    public async Task ANewSummaryKeepsTheCorrectionsAndAddsToTheCost()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("owner", "model", ct);
        async Task<ChatSummary?> GetAsync() => (await store.GetAsync("owner", chat.Id, ct))!.Summary;
        ChatSummary Create(int through, string content, decimal? cost) =>
            new(through, content, "ignored", DateTimeOffset.UnixEpoch, "online:anthropic/a", cost);

        Assert.Null(await GetAsync());
        Assert.False(await store.CorrectSummaryAsync("owner", chat.Id, "Too soon", ct));
        Assert.False(await store.SaveSummaryAsync("other", chat.Id, 0, Create(2, "First", 1), ct));
        Assert.True(await store.SaveSummaryAsync("owner", chat.Id, 0, Create(2, "First", null), ct));
        Assert.Equal(Create(2, "First", null) with { Corrections = "" }, await GetAsync());
        Assert.False(await store.CorrectSummaryAsync("other", chat.Id, "Not mine", ct));
        Assert.True(await store.CorrectSummaryAsync("owner", chat.Id, "It is 88 Nm", ct));

        // Another tab has already replaced the summary that this one was made from.
        Assert.False(await store.SaveSummaryAsync("owner", chat.Id, 0, Create(4, "Stale", 1), ct));
        Assert.True(await store.SaveSummaryAsync("owner", chat.Id, 2, Create(6, "Second", 0.25m), ct));
        Assert.True(await store.SaveSummaryAsync("owner", chat.Id, 6, Create(8, "Third", 0.5m), ct));
        Assert.Equal(Create(8, "Third", 0.75m) with { Corrections = "It is 88 Nm" }, await GetAsync());

        Assert.True(await store.DeleteAsync("owner", chat.Id, ct));
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM chat_summaries;";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public async Task ReplacesOnlyTheLastReplyThatTheCallerHasSeen()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("owner", "model", ct);
        async Task<ChatMessage> AddAsync(int count, string role, string content) =>
            (await store.AppendAsync("owner", chat.Id, count, role, content, false, ct: ct)).Message!;
        async Task<ChatAppendStatus> ReplaceAsync(string user, DateTimeOffset previous, string content) =>
            (await store.ReplaceReplyAsync(user, chat.Id, previous, null, content, true, ct: ct)).Status;

        var question = await AddAsync(0, "user", "First question");
        Assert.Equal(ChatAppendStatus.Conflict, await ReplaceAsync("owner", question.CreatedAt, "not a reply"));
        var first = await AddAsync(1, "assistant", "First reply");
        await AddAsync(2, "user", "Second question");
        Assert.Equal(ChatAppendStatus.Conflict, await ReplaceAsync("owner", first.CreatedAt, "reply is not last"));
        var second = await AddAsync(3, "assistant", "Second reply");
        Assert.Equal(ChatAppendStatus.Conflict, await ReplaceAsync("owner", first.CreatedAt, "wrong reply"));
        Assert.Equal(ChatAppendStatus.NotFound, await ReplaceAsync("other", second.CreatedAt, "not mine"));

        var before = (await store.GetAsync("owner", chat.Id, ct))!;
        Assert.Equal(["First question", "First reply", "Second question", "Second reply"],
            before.Messages.Select(m => m.Content));
        // A conflict leaves the chat's position in the list alone too.
        Assert.Equal(second.CreatedAt, before.Session.UpdatedAt);

        Assert.Equal(ChatAppendStatus.Added, await ReplaceAsync("owner", second.CreatedAt, "Better reply"));
        Assert.Equal(ChatAppendStatus.Conflict, await ReplaceAsync("owner", second.CreatedAt, "stale"));
        var after = (await store.GetAsync("owner", chat.Id, ct))!;
        Assert.Equal(before.Messages.Take(3), after.Messages.Take(3));
        Assert.Equal((4, "Better reply", true),
            (after.Messages[3].Sequence, after.Messages[3].Content, after.Messages[3].IsPartial));
        Assert.Equal(4, after.Messages.Count);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("My title", true)]
    public async Task ReplacesAMessageTogetherWithItsReply(string? title, bool hasReply)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("local", "model", ct);
        var last = (await store.AppendAsync("local", chat.Id, 0, "user", "Old  question", false, ct: ct)).Message!;
        if (hasReply)
        {
            last = (await store.AppendAsync("local", chat.Id, 1, "assistant", "Old reply", true, ct: ct)).Message!;
        }
        if (title is not null)
        {
            await store.RenameAsync("local", chat.Id, title, ct);
        }

        var stale = await store.ReplaceReplyAsync("local", chat.Id, last.CreatedAt.AddTicks(1), "No", "No", false, ct: ct);
        Assert.Equal(ChatAppendStatus.Conflict, stale.Status);
        Assert.Equal("Old  question", (await store.GetAsync("local", chat.Id, ct))!.Messages[0].Content);

        var result = await store.ReplaceReplyAsync(
            "local", chat.Id, last.CreatedAt, "New question", "New reply", false, ct: ct);
        Assert.Equal(ChatAppendStatus.Added, result.Status);
        var detail = (await store.GetAsync("local", chat.Id, ct))!;
        Assert.Equal([(1, "user", "New question"), (2, "assistant", "New reply")],
            detail.Messages.Select(m => (m.Sequence, m.Role, m.Content)));
        Assert.Equal(result.Message, detail.Messages[1]);
        Assert.Equal(title ?? "New question", detail.Session.Title);
    }

    [Fact]
    public async Task EditingALaterMessageKeepsTheTitle()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("local", "model", ct);
        await store.AppendAsync("local", chat.Id, 0, "user", "Same", false, ct: ct);
        await store.AppendAsync("local", chat.Id, 1, "assistant", "Reply", false, ct: ct);
        var last = (await store.AppendAsync("local", chat.Id, 2, "user", "Same", false, ct: ct)).Message!;
        await store.ReplaceReplyAsync("local", chat.Id, last.CreatedAt, "Different", "Reply 2", false, ct: ct);
        var detail = (await store.GetAsync("local", chat.Id, ct))!;
        Assert.Equal("Same", detail.Session.Title);
        Assert.Equal(["Same", "Reply", "Different", "Reply 2"], detail.Messages.Select(m => m.Content));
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
        await store.AppendAsync("local", chat.Id, 0, "user", "hello", false, ct: ct);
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
    public async Task KeepsWhichModelWroteAReplyAndWhatItUsed()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("local", "first", ct);
        await store.AppendAsync("local", chat.Id, 0, "user", "Question", false, ct: ct);
        var added = await store.AppendAsync("local", chat.Id, 1, "assistant", "Reply", false,
            new ReplyDetails("first", new TokenUse(120, 30, 10, 0.000375m)), ct);
        // Changing the model later must not change who wrote the earlier reply.
        Assert.True(await store.ChangeModelAsync("local", chat.Id, "first", "second", ct));
        var messages = (await store.GetAsync("local", chat.Id, ct))!.Messages;
        Assert.Null(messages[0].Model);
        Assert.Equal(("first", new TokenUse(120, 30, 10, 0.000375m)), (messages[1].Model, messages[1].Tokens));
        Assert.Equal(added.Message, messages[1]);

        var replaced = await store.ReplaceReplyAsync("local", chat.Id, messages[1].CreatedAt, null, "Better", false,
            new ReplyDetails("second", new TokenUse(130, 40)), ct);
        var reply = (await store.GetAsync("local", chat.Id, ct))!.Messages[1];
        Assert.Equal(("second", new TokenUse(130, 40)), (reply.Model, reply.Tokens));
        Assert.Equal(replaced.Message, reply);

        // A reply without details must not keep those of the one it replaces.
        await store.ReplaceReplyAsync("local", chat.Id, reply.CreatedAt, null, "Unknown", false, ct: ct);
        reply = (await store.GetAsync("local", chat.Id, ct))!.Messages[1];
        Assert.Null(reply.Model);
        Assert.Null(reply.Tokens);
    }

    [Fact]
    public async Task VersionSixChatsMigrateWithoutGuessingTheirModel()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SqliteChatSessionStore(ConnectionString);
        var chat = await store.CreateAsync("local", "model", ct);
        await store.AppendAsync("local", chat.Id, 0, "user", "Question", false, ct: ct);
        await store.AppendAsync("local", chat.Id, 1, "assistant", "Reply", true, ct: ct);
        var before = (await store.GetAsync("local", chat.Id, ct))!;
        using (var connection = new SqliteConnection(ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE memory_category_undo;
                DROP TABLE chat_summaries;
                ALTER TABLE chat_messages DROP COLUMN memories;
                ALTER TABLE chat_messages DROP COLUMN model;
                ALTER TABLE chat_messages DROP COLUMN input_tokens;
                ALTER TABLE chat_messages DROP COLUMN output_tokens;
                ALTER TABLE chat_messages DROP COLUMN reasoning_tokens;
                ALTER TABLE chat_messages DROP COLUMN cost;
                PRAGMA user_version = 6;
                """;
            command.ExecuteNonQuery();
        }

        var after = (await new SqliteChatSessionStore(ConnectionString).GetAsync("local", chat.Id, ct))!;
        Assert.Equal(before.Session, after.Session);
        Assert.Equal(before.Messages, after.Messages);
        Assert.All(after.Messages, m => Assert.Null(m.Model));
        Assert.True(File.Exists(Path.ChangeExtension(_path, "before-update.foxmem")));
    }

    [Fact]
    public async Task VersionFiveDatabaseMigratesWithoutLosingMemories()
    {
        var ct = TestContext.Current.CancellationToken;
        var memoryStore = new SqliteMemoryStore(ConnectionString);
        var memory = new Memory { UserId = "local", Content = "Keep me", Type = MemoryType.Semantic };
        await memoryStore.UpsertAsync(memory, ct);
        // Simulate the previous schema by removing everything from version 6 onwards.
        using (var connection = new SqliteConnection(ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE memory_category_undo; DROP TABLE chat_summaries; DROP TABLE chat_messages; DROP TABLE chat_sessions; PRAGMA user_version = 5;";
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
