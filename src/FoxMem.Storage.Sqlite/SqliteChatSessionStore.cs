using System.Globalization;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

public sealed class SqliteChatSessionStore : IChatSessionStore
{
    private readonly string _connectionString;

    public SqliteChatSessionStore(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString) { ForeignKeys = true };
        _connectionString = builder.ToString();
        SqliteSchema.Initialise(_connectionString);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static string Timestamp(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ReadTime(SqliteDataReader reader, int index) =>
        DateTimeOffset.Parse(reader.GetString(index), CultureInfo.InvariantCulture);

    private static ChatSession ReadSession(SqliteDataReader reader) =>
        new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2),
            ReadTime(reader, 3), ReadTime(reader, 4));

    public Task<IReadOnlyList<ChatSession>> ListAsync(string userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, model, created_at, updated_at FROM chat_sessions
            WHERE user_id = $user ORDER BY updated_at DESC, id;
            """;
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        var sessions = new List<ChatSession>();
        while (reader.Read())
        { ct.ThrowIfCancellationRequested(); sessions.Add(ReadSession(reader)); }
        return Task.FromResult<IReadOnlyList<ChatSession>>(sessions);
    }

    public Task<ChatSessionDetail?> GetAsync(string userId, Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.CommandText = """
            SELECT id, title, model, created_at, updated_at FROM chat_sessions
            WHERE user_id = $user AND id = $id;
            """;
        ChatSession session;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return Task.FromResult<ChatSessionDetail?>(null);
            }

            session = ReadSession(reader);
        }

        command.CommandText = """
            SELECT sequence, role, content, created_at, is_partial FROM chat_messages
            WHERE user_id = $user AND session_id = $id ORDER BY sequence;
            """;
        var messages = new List<ChatMessage>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                messages.Add(new ChatMessage(reader.GetInt32(0), reader.GetString(1),
                    reader.GetString(2), ReadTime(reader, 3), reader.GetInt32(4) != 0));
            }
        }
        transaction.Commit();
        return Task.FromResult<ChatSessionDetail?>(new(session, messages));
    }

    public Task<ChatSession> CreateAsync(string userId, string model, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var session = new ChatSession(Guid.NewGuid(), "New chat", model, now, now);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO chat_sessions(user_id, id, title, model, created_at, updated_at)
            VALUES ($user, $id, $title, $model, $now, $now);
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", session.Id.ToString());
        command.Parameters.AddWithValue("$title", session.Title);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.ExecuteNonQuery();
        return Task.FromResult(session);
    }

    public async Task<bool> ChangeModelAsync(
        string userId, Guid id, string previous, string model, CancellationToken ct = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions SET model = $model, updated_at = $now
            WHERE user_id = $user AND id = $id AND model = $previous;
            """;
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$previous", previous);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public Task<bool> RenameAsync(string userId, Guid id, string title, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions SET title = $title, updated_at = $now
            WHERE user_id = $user AND id = $id;
            """;
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        return Task.FromResult(command.ExecuteNonQuery() == 1);
    }

    public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM chat_sessions WHERE user_id = $user AND id = $id;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        return Task.FromResult(command.ExecuteNonQuery() == 1);
    }

    public Task<ChatAppendResult> AppendAsync(string userId, Guid id, int expectedCount,
        string role, string content, bool isPartial, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        // A non-deferred transaction serialises the sequence check and append.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.CommandText = "SELECT title FROM chat_sessions WHERE user_id = $user AND id = $id;";
        if (command.ExecuteScalar() is not string title)
        {
            return Task.FromResult(new ChatAppendResult(ChatAppendStatus.NotFound));
        }

        command.CommandText = """
            SELECT COALESCE(MAX(sequence), 0) FROM chat_messages
            WHERE user_id = $user AND session_id = $id;
            """;
        var count = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        // Require a user turn before an assistant response. Reject stale UI writes.
        if (count != expectedCount || (role == "user" && count % 2 != 0) || (role == "assistant" && count % 2 != 1))
        {
            return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Conflict));
        }

        var now = DateTimeOffset.UtcNow;
        var message = new ChatMessage(count + 1, role, content, now, isPartial);
        command.CommandText = """
            INSERT INTO chat_messages(user_id, session_id, sequence, role, content, created_at, is_partial)
            VALUES ($user, $id, $sequence, $role, $content, $now, $partial);
            """;
        command.Parameters.AddWithValue("$sequence", message.Sequence);
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.Parameters.AddWithValue("$partial", isPartial ? 1 : 0);
        command.ExecuteNonQuery();

        command.CommandText = """
            UPDATE chat_sessions SET title = $title, updated_at = $now
            WHERE user_id = $user AND id = $id;
            """;
        if (count == 0 && title == "New chat")
        {
            var clean = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            title = clean.Length > 72 ? clean[..72].TrimEnd() + "…" : clean;
            // Avoid splitting a Unicode surrogate pair.
            if (title.Length >= 2 && char.IsHighSurrogate(title[^2]))
            {
                title = title[..^2] + "…";
            }
        }
        command.Parameters.AddWithValue("$title", title);
        command.ExecuteNonQuery();
        transaction.Commit();
        return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Added, message));
    }

    public Task<ChatAppendResult> ReplaceReplyAsync(string userId, Guid id, DateTimeOffset previous,
        string content, bool isPartial, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var now = DateTimeOffset.UtcNow;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.CommandText = "UPDATE chat_sessions SET updated_at = $now WHERE user_id = $user AND id = $id;";
        if (command.ExecuteNonQuery() == 0)
        {
            return Task.FromResult(new ChatAppendResult(ChatAppendStatus.NotFound));
        }

        // The time identifies the reply, so another tab cannot replace one that it has not shown.
        command.CommandText = """
            UPDATE chat_messages SET content = $content, created_at = $now, is_partial = $partial
            WHERE user_id = $user AND session_id = $id AND role = 'assistant' AND created_at = $previous
                AND sequence = (SELECT MAX(sequence) FROM chat_messages WHERE user_id = $user AND session_id = $id)
            RETURNING sequence;
            """;
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$partial", isPartial ? 1 : 0);
        command.Parameters.AddWithValue("$previous", Timestamp(previous));
        if (command.ExecuteScalar() is not long sequence)
        {
            return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Conflict));
        }

        transaction.Commit();
        return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Added,
            new ChatMessage((int)sequence, "assistant", content, now, isPartial)));
    }
}
