using System.Globalization;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

public sealed class SqliteMemoryStore : IMemoryStore, IMemoryRetriever
{
    private readonly string _connectionString;

    public SqliteMemoryStore(string connectionString)
    {
        _connectionString = connectionString;

        SqliteSchema.Initialise(_connectionString);
    }

    private SqliteConnection CreateConnection()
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

    public Task UpsertAsync(Memory memory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = CreateConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO memories (
                id,
                user_id,
                content,
                type,
                subject,
                tags,
                importance,
                confidence,
                is_pinned,
                source_conversation_id,
                created_at,
                updated_at,
                expires_at
            )
            VALUES (
                $id,
                $userId,
                $content,
                $type,
                $subject,
                $tags,
                $importance,
                $confidence,
                $isPinned,
                $sourceConversationId,
                $createdAt,
                $updatedAt,
                $expiresAt
            )
            ON CONFLICT(user_id, id) DO UPDATE SET
                content = excluded.content,
                type = excluded.type,
                subject = excluded.subject,
                tags = excluded.tags,
                importance = excluded.importance,
                confidence = excluded.confidence,
                is_pinned = excluded.is_pinned,
                source_conversation_id =
                    excluded.source_conversation_id,
                updated_at = excluded.updated_at,
                expires_at = excluded.expires_at;
            """;

        command.Parameters.AddWithValue(
            "$id", memory.Id.ToString());

        command.Parameters.AddWithValue(
            "$userId", memory.UserId);

        command.Parameters.AddWithValue(
            "$content", memory.Content);

        command.Parameters.AddWithValue(
            "$type", (int)memory.Type);

        command.Parameters.AddWithValue(
            "$subject", (object?)memory.Subject ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "$tags", JsonSerializer.Serialize(memory.Tags));

        command.Parameters.AddWithValue(
            "$importance", memory.Importance);

        command.Parameters.AddWithValue(
            "$confidence", memory.Confidence);

        command.Parameters.AddWithValue(
            "$isPinned", memory.IsPinned ? 1 : 0);

        command.Parameters.AddWithValue(
            "$sourceConversationId",
            (object?)memory.SourceConversationId ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "$createdAt", FormatDate(memory.CreatedAt));

        command.Parameters.AddWithValue(
            "$updatedAt", FormatDate(memory.UpdatedAt));

        command.Parameters.AddWithValue(
            "$expiresAt",
            memory.ExpiresAt is { } expiry
                ? FormatDate(expiry)
                : DBNull.Value);

        command.ExecuteNonQuery();

        return Task.CompletedTask;
    }

    public Task<Memory?> GetAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = CreateConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT *
            FROM memories
            WHERE user_id = $userId
              AND id = $id;
            """;

        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$id", id.ToString());

        using var reader = command.ExecuteReader();

        Memory? memory = reader.Read()
            ? ReadMemory(reader)
            : null;

        return Task.FromResult(memory);
    }

    public Task<IReadOnlyList<Memory>> GetAllAsync(string userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = CreateConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT *
            FROM memories
            WHERE user_id = $userId
            ORDER BY updated_at DESC, id;
            """;

        command.Parameters.AddWithValue("$userId", userId);

        using var reader = command.ExecuteReader();

        var memories = new List<Memory>();

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            memories.Add(ReadMemory(reader));
        }

        return Task.FromResult<IReadOnlyList<Memory>>(memories);
    }

    public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = CreateConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            DELETE FROM memories
            WHERE user_id = $userId
              AND id = $id;
            """;

        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$id", id.ToString());

        return Task.FromResult(
            command.ExecuteNonQuery() > 0);
    }

    public Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
    string userId,
    string query,
    int limit = 10,
    CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);

        var ftsQuery = FtsQueryBuilder.Build(query);

        if (string.IsNullOrWhiteSpace(ftsQuery))
        {
            return Task.FromResult<IReadOnlyList<MemorySearchResult>>(
                []);
        }

        using var connection = CreateConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
        SELECT
            m.*,
            -bm25(
                memories_fts,
                0.0,
                0.0,
                1.0,
                2.0,
                1.5
            ) AS score
        FROM memories_fts
        INNER JOIN memories AS m
            ON m.id = memories_fts.memory_id
            AND m.user_id = memories_fts.user_id
        WHERE memories_fts MATCH $query
            AND m.user_id = $userId
            AND (
                m.expires_at IS NULL
                OR m.expires_at > $now
            )
        ORDER BY
            score DESC,
            m.is_pinned DESC,
            m.importance DESC,
            m.updated_at DESC,
            m.id
        LIMIT $limit;
        """;

        command.Parameters.AddWithValue(
            "$query", ftsQuery);

        command.Parameters.AddWithValue(
            "$userId", userId);

        command.Parameters.AddWithValue(
            "$now", FormatDate(DateTimeOffset.UtcNow));

        command.Parameters.AddWithValue(
            "$limit", limit);

        using var reader = command.ExecuteReader();

        var results = new List<MemorySearchResult>();

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var memory = ReadMemory(reader);

            var score = reader.GetDouble(
                reader.GetOrdinal("score"));

            results.Add(new MemorySearchResult(
                memory, score));
        }

        return Task.FromResult<
            IReadOnlyList<MemorySearchResult>>(results);
    }

    private static Memory ReadMemory(SqliteDataReader reader)
    {
        return new Memory
        {
            Id = Guid.Parse(reader.GetString(0)),
            UserId = reader.GetString(1),
            Content = reader.GetString(2),
            Type = (MemoryType)reader.GetInt32(3),
            Subject = GetNullableString(reader, 4),

            Tags = JsonSerializer.Deserialize<string[]>(
                reader.GetString(5)) ?? [],

            Importance = reader.GetDouble(6),
            Confidence = reader.GetDouble(7),
            IsPinned = reader.GetInt32(8) != 0,
            SourceConversationId = GetNullableString(reader, 9),

            CreatedAt = ParseDate(reader.GetString(10)),
            UpdatedAt = ParseDate(reader.GetString(11)),

            ExpiresAt = reader.IsDBNull(12)
                ? null
                : ParseDate(reader.GetString(12))
        };
    }

    private static string? GetNullableString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal)
            ? null
            : reader.GetString(ordinal);
    }

    private static string FormatDate(DateTimeOffset date)
        => date.ToUniversalTime().ToString(
            "O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseDate(string date)
        => DateTimeOffset.Parse(
            date, CultureInfo.InvariantCulture);
}
