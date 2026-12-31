using System.Globalization;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

public sealed class SqliteMemoryCategoryStore : IMemoryCategoryStore
{
    private readonly string _connectionString;

    public SqliteMemoryCategoryStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    public Task<IReadOnlyList<Guid>> ApplyAsync(string userId, Guid runId,
        IReadOnlyList<MemoryCategoryChange> changes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        // Taking the write lock first means that nothing can edit a memory between the check and the change.
        using var transaction = connection.BeginTransaction(deferred: false);
        var changed = new List<Guid>();

        foreach (var change in changes)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // The first change in a run holds the oldest categories, so a second one only updates what is current.
            command.CommandText = """
                INSERT INTO memory_category_undo (
                    user_id, memory_id, run_id, changed_at,
                    old_type, old_subject, old_tags, new_type, new_subject, new_tags
                )
                SELECT user_id, id, $runId, $now, type, subject, tags, $type, $subject, $tags
                FROM memories
                WHERE user_id = $userId AND id = $id AND updated_at = $updatedAt
                    AND (type IS NOT $type OR subject IS NOT $subject OR tags IS NOT $tags)
                ON CONFLICT(user_id, memory_id) DO UPDATE SET
                    old_type = CASE WHEN run_id = excluded.run_id THEN old_type ELSE excluded.old_type END,
                    old_subject = CASE WHEN run_id = excluded.run_id THEN old_subject ELSE excluded.old_subject END,
                    old_tags = CASE WHEN run_id = excluded.run_id THEN old_tags ELSE excluded.old_tags END,
                    run_id = excluded.run_id,
                    changed_at = excluded.changed_at,
                    new_type = excluded.new_type,
                    new_subject = excluded.new_subject,
                    new_tags = excluded.new_tags;
                """;
            command.Parameters.AddWithValue("$runId", runId.ToString());
            command.Parameters.AddWithValue("$now", FormatDate(DateTimeOffset.UtcNow));
            AddChange(command, userId, change);

            if (command.ExecuteNonQuery() == 0)
            {
                continue;
            }

            // updated_at stays, as it says when the text was last known to be right.
            command.CommandText = """
                UPDATE memories SET type = $type, subject = $subject, tags = $tags
                WHERE user_id = $userId AND id = $id;
                """;
            command.ExecuteNonQuery();
            changed.Add(change.Id);
        }

        if (changed.Count > 0)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM memory_category_undo WHERE user_id = $userId AND run_id <> $runId;";
            command.Parameters.AddWithValue("$userId", userId);
            command.Parameters.AddWithValue("$runId", runId.ToString());
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return Task.FromResult<IReadOnlyList<Guid>>(changed);
    }

    public Task<MemoryCategoryUndo?> GetUndoAsync(string userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT COUNT(*), MAX(undo.changed_at)
            FROM memory_category_undo AS undo
            INNER JOIN memories AS memory ON memory.user_id = undo.user_id AND memory.id = undo.memory_id
            WHERE undo.user_id = $userId AND {IsUnchanged};
            """;
        command.Parameters.AddWithValue("$userId", userId);
        using var reader = command.ExecuteReader();
        reader.Read();
        var count = reader.GetInt32(0);
        return Task.FromResult(count == 0
            ? null
            : new MemoryCategoryUndo(count, DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture)));
    }

    public Task<int> UndoAsync(string userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            UPDATE memories AS memory
            SET type = undo.old_type, subject = undo.old_subject, tags = undo.old_tags
            FROM memory_category_undo AS undo
            WHERE memory.user_id = $userId AND undo.user_id = memory.user_id AND undo.memory_id = memory.id
                AND {IsUnchanged};
            """;
        command.Parameters.AddWithValue("$userId", userId);
        var restored = command.ExecuteNonQuery();
        command.CommandText = "DELETE FROM memory_category_undo WHERE user_id = $userId;";
        command.ExecuteNonQuery();
        transaction.Commit();
        return Task.FromResult(restored);
    }

    /// <summary>The user may have changed the categories by hand since. Undo must not lose that.</summary>
    private const string IsUnchanged =
        "memory.type IS undo.new_type AND memory.subject IS undo.new_subject AND memory.tags IS undo.new_tags";

    private static void AddChange(SqliteCommand command, string userId, MemoryCategoryChange change)
    {
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$id", change.Id.ToString());
        command.Parameters.AddWithValue("$updatedAt", FormatDate(change.UpdatedAt));
        command.Parameters.AddWithValue("$type", (int)change.Categories.Type);
        command.Parameters.AddWithValue("$subject", (object?)change.Categories.Subject ?? DBNull.Value);
        command.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(change.Categories.Tags));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string FormatDate(DateTimeOffset date) =>
        date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
