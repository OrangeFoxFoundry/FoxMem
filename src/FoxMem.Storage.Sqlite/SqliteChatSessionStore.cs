using System.Globalization;
using System.Text.Json;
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

    private static TokenUse? ReadTokens(SqliteDataReader reader) => reader.IsDBNull(6) || reader.IsDBNull(7)
        ? null
        : new TokenUse(reader.GetInt32(6), reader.GetInt32(7), reader.IsDBNull(8) ? null : reader.GetInt32(8),
            reader.IsDBNull(9) ? null : (decimal)reader.GetDouble(9));

    private static void AddDetails(SqliteCommand command, ReplyDetails? details)
    {
        command.Parameters.AddWithValue("$model", (object?)details?.Model ?? DBNull.Value);
        command.Parameters.AddWithValue("$input", (object?)details?.Tokens?.Input ?? DBNull.Value);
        command.Parameters.AddWithValue("$output", (object?)details?.Tokens?.Output ?? DBNull.Value);
        command.Parameters.AddWithValue("$reasoning", (object?)details?.Tokens?.Reasoning ?? DBNull.Value);
        command.Parameters.AddWithValue("$cost", (object?)(double?)details?.Tokens?.Cost ?? DBNull.Value);
        command.Parameters.AddWithValue("$memories",
            details?.Memories is { } memories ? JsonSerializer.Serialize(memories) : DBNull.Value);
    }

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
            SELECT sequence, role, content, created_at, is_partial,
                model, input_tokens, output_tokens, reasoning_tokens, cost, memories
            FROM chat_messages
            WHERE user_id = $user AND session_id = $id ORDER BY sequence;
            """;
        var messages = new List<ChatMessage>();
        var sent = new Dictionary<int, IReadOnlyList<Guid>>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                messages.Add(new ChatMessage(reader.GetInt32(0), reader.GetString(1),
                    reader.GetString(2), ReadTime(reader, 3), reader.GetInt32(4) != 0,
                    reader.IsDBNull(5) ? null : reader.GetString(5), ReadTokens(reader)));
                if (!reader.IsDBNull(10))
                {
                    sent[messages.Count - 1] = ReadIds(reader.GetString(10));
                }
            }
        }

        if (sent.Count > 0)
        {
            var saved = ReadMemories(command);
            foreach (var (index, ids) in sent)
            {
                messages[index] = messages[index] with
                {
                    Memories = ids.Select(memory => saved.TryGetValue(memory, out var found)
                        ? new SentMemory(memory, found.Content, found.UpdatedAt > messages[index].CreatedAt)
                        : new SentMemory(memory, null, false)).ToArray()
                };
            }
        }

        command.CommandText = """
            SELECT through_sequence, content, corrections, created_at, model, cost FROM chat_summaries
            WHERE user_id = $user AND session_id = $id;
            """;
        ChatSummary? summary = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                summary = new ChatSummary(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                    ReadTime(reader, 3), reader.GetString(4), reader.IsDBNull(5) ? null : (decimal)reader.GetDouble(5));
            }
        }
        transaction.Commit();
        return Task.FromResult<ChatSessionDetail?>(new(session, messages, summary));
    }

    private static IReadOnlyList<Guid> ReadIds(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Guid[]>(json) ?? [];
        }
        catch (JsonException)
        {
            // An edited backup could contain anything. The chat should still open.
            return [];
        }
    }

    private static Dictionary<Guid, (string Content, DateTimeOffset UpdatedAt)> ReadMemories(SqliteCommand command)
    {
        command.CommandText = """
            SELECT id, content, updated_at FROM memories
            WHERE user_id = $user AND id IN (
                SELECT sent.value FROM chat_messages, json_each(chat_messages.memories) AS sent
                WHERE chat_messages.user_id = $user AND chat_messages.session_id = $id);
            """;
        var memories = new Dictionary<Guid, (string, DateTimeOffset)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            memories[Guid.Parse(reader.GetString(0))] = (reader.GetString(1), ReadTime(reader, 2));
        }

        return memories;
    }

    public async Task<bool> SaveSummaryAsync(string userId, Guid id, int previousThrough, ChatSummary summary,
        CancellationToken ct = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO chat_summaries(user_id, session_id, through_sequence, content, created_at, model, cost)
            SELECT user_id, id, $through, $content, $now, $model, $cost FROM chat_sessions
            WHERE user_id = $user AND id = $id
            ON CONFLICT (user_id, session_id) DO UPDATE
                SET through_sequence = excluded.through_sequence, content = excluded.content,
                    created_at = excluded.created_at, model = excluded.model,
                    cost = CASE WHEN cost IS NULL AND excluded.cost IS NULL THEN NULL
                        ELSE COALESCE(cost, 0) + COALESCE(excluded.cost, 0) END
                WHERE through_sequence = $previous;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$previous", previousThrough);
        command.Parameters.AddWithValue("$through", summary.Through);
        command.Parameters.AddWithValue("$content", summary.Content);
        command.Parameters.AddWithValue("$now", Timestamp(summary.CreatedAt));
        command.Parameters.AddWithValue("$model", summary.Model);
        command.Parameters.AddWithValue("$cost", (object?)(double?)summary.Cost ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> CorrectSummaryAsync(string userId, Guid id, string corrections,
        CancellationToken ct = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_summaries SET corrections = $corrections WHERE user_id = $user AND session_id = $id;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$corrections", corrections);
        return await command.ExecuteNonQueryAsync(ct) == 1;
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
        string role, string content, bool isPartial, ReplyDetails? details = null, CancellationToken ct = default)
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
        var message = new ChatMessage(count + 1, role, content, now, isPartial, details?.Model, details?.Tokens);
        command.CommandText = """
            INSERT INTO chat_messages(user_id, session_id, sequence, role, content, created_at, is_partial,
                model, input_tokens, output_tokens, reasoning_tokens, cost, memories)
            VALUES ($user, $id, $sequence, $role, $content, $now, $partial, $model, $input, $output, $reasoning, $cost,
                $memories);
            """;
        command.Parameters.AddWithValue("$sequence", message.Sequence);
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.Parameters.AddWithValue("$partial", isPartial ? 1 : 0);
        AddDetails(command, details);
        command.ExecuteNonQuery();

        command.CommandText = """
            UPDATE chat_sessions SET title = $title, updated_at = $now
            WHERE user_id = $user AND id = $id;
            """;
        if (count == 0 && title == "New chat")
        {
            title = CreateTitle(content);
        }
        command.Parameters.AddWithValue("$title", title);
        command.ExecuteNonQuery();
        transaction.Commit();
        return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Added, message));
    }

    private static string CreateTitle(string content)
    {
        var clean = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var title = clean.Length > 72 ? clean[..72].TrimEnd() + "…" : clean;
        // Avoid splitting a Unicode surrogate pair.
        return title.Length >= 2 && char.IsHighSurrogate(title[^2]) ? title[..^2] + "…" : title;
    }

    public Task<ChatAppendResult> ReplaceReplyAsync(string userId, Guid id, DateTimeOffset previous, string? question,
        string content, bool isPartial, ReplyDetails? details = null, CancellationToken ct = default)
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

        command.CommandText = """
            SELECT sequence, role, created_at FROM chat_messages
            WHERE user_id = $user AND session_id = $id ORDER BY sequence DESC LIMIT 1;
            """;
        int sequence;
        using (var reader = command.ExecuteReader())
        {
            // The time identifies the message, so another tab cannot replace one that it has not shown.
            if (!reader.Read() || reader.GetString(2) != Timestamp(previous) ||
                (reader.GetString(1) == "user" && question is null))
            {
                return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Conflict));
            }

            sequence = reader.GetInt32(0) + (reader.GetString(1) == "user" ? 1 : 0);
        }

        command.Parameters.AddWithValue("$sequence", sequence);
        if (question is not null)
        {
            ReplaceQuestion(command, question, isFirst: sequence == 2);
        }

        command.CommandText = """
            INSERT INTO chat_messages(user_id, session_id, sequence, role, content, created_at, is_partial,
                model, input_tokens, output_tokens, reasoning_tokens, cost, memories)
            VALUES ($user, $id, $sequence, 'assistant', $content, $now, $partial, $model, $input, $output, $reasoning,
                $cost, $memories)
            ON CONFLICT (user_id, session_id, sequence) DO UPDATE
                SET content = excluded.content, created_at = excluded.created_at, is_partial = excluded.is_partial,
                    model = excluded.model, input_tokens = excluded.input_tokens,
                    output_tokens = excluded.output_tokens, reasoning_tokens = excluded.reasoning_tokens,
                    cost = excluded.cost, memories = excluded.memories;
            """;
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$partial", isPartial ? 1 : 0);
        AddDetails(command, details);
        command.ExecuteNonQuery();
        transaction.Commit();
        return Task.FromResult(new ChatAppendResult(ChatAppendStatus.Added,
            new ChatMessage(sequence, "assistant", content, now, isPartial, details?.Model, details?.Tokens)));
    }

    private static void ReplaceQuestion(SqliteCommand command, string question, bool isFirst)
    {
        command.Parameters.AddWithValue("$question", question);
        if (isFirst)
        {
            command.CommandText = """
                SELECT content FROM chat_messages
                WHERE user_id = $user AND session_id = $id AND sequence = $sequence - 1;
                """;
            // Only a title that came from the old message follows the change. Keep one that the user chose.
            command.Parameters.AddWithValue("$oldTitle", CreateTitle((string)command.ExecuteScalar()!));
            command.Parameters.AddWithValue("$newTitle", CreateTitle(question));
            command.CommandText = """
                UPDATE chat_sessions SET title = $newTitle
                WHERE user_id = $user AND id = $id AND title = $oldTitle;
                """;
            command.ExecuteNonQuery();
        }

        command.CommandText = """
            UPDATE chat_messages SET content = $question
            WHERE user_id = $user AND session_id = $id AND sequence = $sequence - 1;
            """;
        command.ExecuteNonQuery();
    }
}
