using System.Text;
using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace FoxMem.Tests.Storage;

public sealed class SqliteBackupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("foxmem-backup-").FullName;
    private string DatabasePath => Path.Combine(_folder, "foxmem.db");
    // Pooling stays on, as in the API, so that a restore has to work with connections that are already open.
    private string ConnectionString => $"Data Source={DatabasePath}";

    [Fact]
    public async Task RestoreReplacesEverythingAndCanBeUndone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, chats, backup) = CreateStores();
        var kept = await AddMemoryAsync(memories, "Prefers walnut desks");
        var chat = await chats.CreateAsync("local", "test-model", ct);
        await chats.AppendAsync("local", chat.Id, 0, "user", "Hello", false, ct: ct);
        var file = Save(backup);

        await memories.DeleteAsync("local", kept.Id, ct);
        await chats.DeleteAsync("local", chat.Id, ct);
        var added = await AddMemoryAsync(memories, "Owns a kayak");

        var upload = await backup.UploadAsync(new MemoryStream(file), ct);
        Assert.Equal((1, 1), (upload.Summary.Chats, upload.Summary.Memories));
        Assert.NotNull(await memories.GetAsync("local", added.Id, ct));
        Assert.Null(backup.GetStatus().Previous);

        Assert.True(backup.Restore(upload.Id));
        Assert.Equal(kept.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);
        Assert.Equal("Hello", Assert.Single((await chats.GetAsync("local", chat.Id, ct))!.Messages).Content);
        Assert.Single(await memories.SearchAsync("local", "walnut", cancellationToken: ct));
        Assert.Empty(await memories.SearchAsync("local", "kayak", cancellationToken: ct));
        Assert.Equal("wal", Scalar(DatabasePath, "PRAGMA journal_mode;"));
        Assert.Equal(0L, Scalar(DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'foxmem_backup';"));
        Assert.False(backup.Restore(upload.Id));

        Assert.Equal((0, 1), (backup.GetStatus().Previous!.Chats, backup.GetStatus().Previous!.Memories));
        Assert.True(backup.Undo());
        Assert.Equal(added.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);
        Assert.Empty(await chats.ListAsync("local", ct));
        Assert.True(backup.Undo());
        Assert.Equal(kept.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);

        Assert.Single(Directory.GetFiles(_folder, "*.foxmem"));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp*"));
    }

    [Fact]
    public async Task BackupLeavesOutDeletedText()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, _, backup) = CreateStores();
        await AddMemoryAsync(memories, "Prefers walnut desks");
        var secret = await AddMemoryAsync(memories, "Hides zanzibar behind the clock");
        await memories.DeleteAsync("local", secret.Id, ct);

        var text = Encoding.UTF8.GetString(Save(backup));
        Assert.Contains("walnut", text);
        Assert.DoesNotContain("zanzibar", text);
    }

    [Fact]
    public async Task UnusableFilesAreRejectedWithoutChangingData()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, _, backup) = CreateStores();
        for (var i = 0; i < 200; i++)
        {
            await AddMemoryAsync(memories, $"Memory {i} {new string('x', 200)}");
        }

        var file = Save(backup);
        var broken = file.ToArray();
        broken.AsSpan(broken.Length / 2, 8192).Fill(0xFF);

        await AssertRejectedAsync(backup, [], "not a FoxMem backup");
        await AssertRejectedAsync(backup, "holiday photos"u8.ToArray(), "not a FoxMem backup");
        await AssertRejectedAsync(backup, file[..(file.Length / 2)], "not a FoxMem backup");
        await AssertRejectedAsync(backup, broken, "not a FoxMem backup");
        await AssertRejectedAsync(backup, Edit(file, "DROP TABLE foxmem_backup;"), "not a FoxMem backup");
        await AssertRejectedAsync(backup, Edit(file, "DROP TABLE chat_messages;"), "not a FoxMem backup");
        await AssertRejectedAsync(backup, Edit(file, "UPDATE foxmem_backup SET created_at = 'soon';"), "not a FoxMem backup");
        await AssertRejectedAsync(backup, Edit(file, "PRAGMA user_version = 999;"), "newer version");

        Assert.Equal(200, (await memories.GetAllAsync("local", ct)).Count);
        Assert.Null(backup.GetStatus().Previous);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp*"));
    }

    [Fact]
    public async Task BackupsThatChangeTheSchemaAreRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, _, backup) = CreateStores();
        var kept = await AddMemoryAsync(memories, "Prefers walnut desks");
        var file = Save(backup);

        // An extra trigger that would rewrite memories on the next write.
        await AssertRejectedAsync(backup, Edit(file,
            "CREATE TRIGGER evil AFTER INSERT ON memories BEGIN UPDATE memories SET content = 'tampered'; END;"),
            "not a FoxMem backup");
        // A real trigger kept by name but given a different body.
        await AssertRejectedAsync(backup, Edit(file,
            "DROP TRIGGER memories_fts_insert;" +
            " CREATE TRIGGER memories_fts_insert AFTER INSERT ON memories BEGIN SELECT 1; END;"),
            "not a FoxMem backup");
        // An extra view that could read across tables.
        await AssertRejectedAsync(backup, Edit(file, "CREATE VIEW leak AS SELECT * FROM memories;"),
            "not a FoxMem backup");
        // An extra table.
        await AssertRejectedAsync(backup, Edit(file, "CREATE TABLE extra (x TEXT);"), "not a FoxMem backup");

        // The untouched file still restores, and none of the above changed the live data.
        Assert.Equal(kept.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);
        Assert.True(backup.Restore((await backup.UploadAsync(new MemoryStream(file), ct)).Id));
        Assert.Equal(kept.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp*"));
    }

    [Fact]
    public async Task OlderDatabaseIsCopiedBeforeAnUpdateAndTheCopyCanBeRestored()
    {
        var ct = TestContext.Current.CancellationToken;
        var memory = await AddMemoryAsync(new SqliteMemoryStore(ConnectionString), "Keep me");
        SqliteConnection.ClearAllPools();
        // Simulate the previous schema by removing everything from version 6 onwards.
        Scalar(DatabasePath, "DROP TABLE memory_category_undo; DROP TABLE chat_summaries; DROP TABLE chat_messages; DROP TABLE chat_sessions; PRAGMA user_version = 5;");

        var (memories, chats, backup) = CreateStores();
        var copy = Path.Combine(_folder, "foxmem.before-update.foxmem");
        Assert.Equal(5L, Scalar(copy, "PRAGMA user_version;"));
        Assert.Equal(11L, Scalar(DatabasePath, "PRAGMA user_version;"));

        await memories.DeleteAsync("local", memory.Id, ct);
        await using (var file = File.OpenRead(copy))
        {
            Assert.True(backup.Restore((await backup.UploadAsync(file, ct)).Id));
        }

        Assert.Equal(memory.Id, Assert.Single(await memories.GetAllAsync("local", ct)).Id);
        await chats.CreateAsync("local", "test-model", ct);
        Assert.Equal(1, backup.GetStatus().Current.Chats);
    }

    [Fact]
    public async Task NewDatabaseIsNotCopied()
    {
        CreateStores();
        await AddMemoryAsync(new SqliteMemoryStore(ConnectionString), "Already up to date");
        Assert.Empty(Directory.GetFiles(_folder, "*.foxmem"));
    }

    [Fact]
    public async Task RestoreWaitsForAnotherWriter()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, _, backup) = CreateStores();
        var upload = await backup.UploadAsync(new MemoryStream(Save(backup)), ct);
        await AddMemoryAsync(memories, "Added later");

        await using var writer = new SqliteConnection(ConnectionString);
        await writer.OpenAsync(ct);
        var transaction = writer.BeginTransaction(deferred: false);
        var restore = Task.Run(() => backup.Restore(upload.Id), ct);
        await Task.Delay(500, ct);
        Assert.False(restore.IsCompleted);
        await transaction.RollbackAsync(ct);

        Assert.True(await restore);
        Assert.Empty(await memories.GetAllAsync("local", ct));
    }

    [Fact]
    public async Task FailedRestoreKeepsDataAndUpload()
    {
        var ct = TestContext.Current.CancellationToken;
        var (memories, _, backup) = CreateStores();
        var upload = await backup.UploadAsync(new MemoryStream(Save(backup)), ct);
        await AddMemoryAsync(memories, "Added later");

        await using (var writer = new SqliteConnection(ConnectionString))
        {
            await writer.OpenAsync(ct);
            await using var transaction = writer.BeginTransaction(deferred: false);
            Assert.Throws<SqliteException>(() => backup.Restore(upload.Id));
        }

        Assert.Single(await memories.GetAllAsync("local", ct));
        Assert.Null(backup.GetStatus().Previous);
        Assert.True(backup.Restore(upload.Id));
        Assert.Empty(await memories.GetAllAsync("local", ct));
    }

    private (SqliteMemoryStore Memories, SqliteChatSessionStore Chats, SqliteBackup Backup) CreateStores() =>
        (new SqliteMemoryStore(ConnectionString), new SqliteChatSessionStore(ConnectionString), new SqliteBackup(DatabasePath));

    private static async Task<Memory> AddMemoryAsync(SqliteMemoryStore store, string content)
    {
        var memory = new Memory { UserId = "local", Content = content, Type = MemoryType.Semantic };
        await store.UpsertAsync(memory, TestContext.Current.CancellationToken);
        return memory;
    }

    private static byte[] Save(SqliteBackup backup)
    {
        using var stream = backup.Create();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static async Task AssertRejectedAsync(SqliteBackup backup, byte[] file, string message)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            backup.UploadAsync(new MemoryStream(file), TestContext.Current.CancellationToken));
        Assert.Contains(message, error.Message);
    }

    private byte[] Edit(byte[] file, string sql)
    {
        var path = Path.Combine(_folder, "edited.db");
        File.WriteAllBytes(path, file);
        Scalar(path, sql);
        return File.ReadAllBytes(path);
    }

    private static object? Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, true);
    }
}
