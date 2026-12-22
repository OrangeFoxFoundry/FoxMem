using System.Globalization;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

public sealed class SqliteMemoryCandidateStore : IMemoryCandidateStore
{
    private readonly string _connectionString;

    public SqliteMemoryCandidateStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    private const string Columns = """
        id, user_id, subject, content, type, tags,
        evidence, importance, status, created_at, reviewed_at
        """;

    public Task<bool> AddAsync(StoredMemoryCandidate candidate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO memory_candidates (
                id, user_id, subject, content, type,
                tags, evidence, importance, status,
                created_at, reviewed_at
            )
            SELECT
                $id, $userId, $subject, $content, $type,
                $tags, $evidence, $importance, 'pending',
                $createdAt, NULL
            WHERE NOT EXISTS (
                SELECT 1 FROM memories
                WHERE user_id = $userId
                  AND content = $content COLLATE NOCASE
                  AND (
                      expires_at IS NULL
                      OR expires_at > $createdAt
                  )
            )
            ON CONFLICT DO NOTHING;
            """;

        command.Parameters.AddWithValue(
            "$id", candidate.Id.ToString());

        command.Parameters.AddWithValue(
            "$userId", candidate.UserId);

        command.Parameters.AddWithValue(
            "$subject", candidate.Subject);

        command.Parameters.AddWithValue(
            "$content", candidate.Content);

        command.Parameters.AddWithValue(
            "$type", candidate.Type);

        command.Parameters.AddWithValue(
            "$tags", JsonSerializer.Serialize(candidate.Tags));

        command.Parameters.AddWithValue(
            "$evidence", candidate.Evidence);

        command.Parameters.AddWithValue(
            "$importance", candidate.Importance);

        command.Parameters.AddWithValue(
            "$createdAt", FormatDate(candidate.CreatedAt));

        return Task.FromResult(
            command.ExecuteNonQuery() == 1);
    }

    public Task<StoredMemoryCandidate?> GetAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = OpenConnection();

        return Task.FromResult(
            ReadCandidate(connection, null, userId, id));
    }

    public Task<IReadOnlyList<StoredMemoryCandidate>> ListAsync(
        string userId,
        CandidateStatus? status = CandidateStatus.Pending,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = $"""
            SELECT {Columns}
            FROM memory_candidates
            WHERE user_id = $userId
              AND ($status IS NULL OR status = $status)
            ORDER BY created_at DESC, id
            LIMIT $limit;
            """;

        command.Parameters.AddWithValue("$userId", userId);

        command.Parameters.AddWithValue(
            "$status", (object?)status?.ToString().ToLowerInvariant() ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "$limit", Math.Clamp(limit, 1, 100));

        using var reader = command.ExecuteReader();

        var results = new List<StoredMemoryCandidate>();

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(ReadRow(reader));
        }

        return Task.FromResult<
            IReadOnlyList<StoredMemoryCandidate>>(results);
    }

    public Task<CandidateReviewResult> ReviewAsync(
        string userId,
        Guid id,
        bool approve,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = OpenConnection();

        using var transaction =
            connection.BeginTransaction(deferred: false);

        var candidate = ReadCandidate(
            connection,
            transaction,
            userId,
            id);

        if (candidate is null)
        {
            return Task.FromResult(
                CandidateReviewResult.NotFound);
        }

        if (candidate.Status != CandidateStatus.Pending)
        {
            return Task.FromResult(
                CandidateReviewResult.AlreadyReviewed);
        }

        var now = DateTimeOffset.UtcNow;

        if (approve)
        {
            if (HasConflict(
                    connection,
                    transaction,
                    candidate))
            {
                return Task.FromResult(
                    CandidateReviewResult.Conflict);
            }

            InsertMemory(
                connection,
                transaction,
                candidate,
                now);
        }

        UpdateStatus(
            connection,
            transaction,
            candidate,
            approve ? CandidateStatus.Approved : CandidateStatus.Rejected,
            now);

        cancellationToken.ThrowIfCancellationRequested();

        transaction.Commit();

        return Task.FromResult(
            approve
                ? CandidateReviewResult.Approved
                : CandidateReviewResult.Rejected);
    }

    private static bool HasConflict(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredMemoryCandidate candidate)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM memories
                WHERE user_id = $userId
                  AND (
                      id = $id
                      OR subject = $subject COLLATE NOCASE
                      OR content = $content COLLATE NOCASE
                  )
            );
            """;

        command.Parameters.AddWithValue(
            "$userId", candidate.UserId);

        command.Parameters.AddWithValue(
            "$id", candidate.Id.ToString());

        command.Parameters.AddWithValue(
            "$subject", candidate.Subject);

        command.Parameters.AddWithValue(
            "$content", candidate.Content);

        return Convert.ToInt64(
            command.ExecuteScalar()) != 0;
    }

    private static void InsertMemory(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredMemoryCandidate candidate,
        DateTimeOffset now)
    {
        var type = candidate.Type switch
        {
            "semantic" => MemoryType.Semantic,
            "episodic" => MemoryType.Episodic,
            "procedural" => MemoryType.Procedural,

            _ => throw new InvalidDataException(
                "Unsupported memory type.")
        };

        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            INSERT INTO memories (
                id, user_id, content, type, subject,
                tags, importance, confidence, is_pinned,
                source_conversation_id, created_at,
                updated_at, expires_at
            )
            VALUES (
                $id, $userId, $content, $type, $subject,
                $tags, $importance, $confidence, 0,
                NULL, $now, $now, NULL
            );
            """;

        command.Parameters.AddWithValue(
            "$id", candidate.Id.ToString());

        command.Parameters.AddWithValue(
            "$userId", candidate.UserId);

        command.Parameters.AddWithValue(
            "$content", candidate.Content);

        command.Parameters.AddWithValue(
            "$type", (int)type);

        command.Parameters.AddWithValue(
            "$subject", candidate.Subject);

        command.Parameters.AddWithValue(
            "$tags", JsonSerializer.Serialize(candidate.Tags));

        command.Parameters.AddWithValue(
            "$importance", candidate.Importance);

        command.Parameters.AddWithValue(
            "$confidence", 0.9);

        command.Parameters.AddWithValue(
            "$now", FormatDate(now));

        command.ExecuteNonQuery();
    }

    private static void UpdateStatus(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredMemoryCandidate candidate,
        CandidateStatus status,
        DateTimeOffset reviewedAt)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            UPDATE memory_candidates
            SET status = $status,
                reviewed_at = $reviewedAt
            WHERE user_id = $userId
              AND id = $id
              AND status = 'pending';
            """;

        command.Parameters.AddWithValue(
            "$status", status.ToString().ToLowerInvariant());

        command.Parameters.AddWithValue(
            "$reviewedAt", FormatDate(reviewedAt));

        command.Parameters.AddWithValue(
            "$userId", candidate.UserId);

        command.Parameters.AddWithValue(
            "$id", candidate.Id.ToString());

        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException(
                "Candidate status could not be updated.");
        }
    }

    private static StoredMemoryCandidate? ReadCandidate(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string userId,
        Guid id)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = $"""
            SELECT {Columns}
            FROM memory_candidates
            WHERE user_id = $userId AND id = $id;
            """;

        command.Parameters.AddWithValue(
            "$userId", userId);

        command.Parameters.AddWithValue(
            "$id", id.ToString());

        using var reader = command.ExecuteReader();

        return reader.Read() ? ReadRow(reader) : null;
    }

    private static StoredMemoryCandidate ReadRow(SqliteDataReader reader)
    {
        return new StoredMemoryCandidate(
            Id: Guid.Parse(reader.GetString(0)),
            UserId: reader.GetString(1),
            Subject: reader.GetString(2),
            Content: reader.GetString(3),
            Type: reader.GetString(4),

            Tags: JsonSerializer.Deserialize<string[]>(
                reader.GetString(5)) ?? [],

            Evidence: reader.GetString(6),
            Importance: reader.GetDouble(7),
            Status: Enum.Parse<CandidateStatus>(reader.GetString(8), ignoreCase: true),

            CreatedAt: DateTimeOffset.Parse(
                reader.GetString(9),
                CultureInfo.InvariantCulture),

            ReviewedAt: reader.IsDBNull(10)
                ? null
                : DateTimeOffset.Parse(
                    reader.GetString(10),
                    CultureInfo.InvariantCulture));
    }

    private SqliteConnection OpenConnection()
    {
        var connection =
            new SqliteConnection(_connectionString);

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

    private static string FormatDate(DateTimeOffset value)
    {
        return value.ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);
    }
}
