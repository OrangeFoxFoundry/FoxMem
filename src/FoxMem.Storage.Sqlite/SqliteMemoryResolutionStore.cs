using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

public sealed class SqliteMemoryResolutionStore : IMemoryResolutionStore
{
    private readonly string _connectionString;

    public SqliteMemoryResolutionStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            Converters =
            {
                new JsonStringEnumConverter<MemoryRelationship>(
                    JsonNamingPolicy.CamelCase,
                    allowIntegerValues: false)
            }
        };

    public Task<bool> SaveAsync(StoredMemoryResolution resolution, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection =
            new SqliteConnection(_connectionString);

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO memory_candidate_resolutions (
                user_id,
                candidate_id,
                recommendation,
                comparison_limit_reached,
                generated_at,
                comparisons
            )
            SELECT
                $userId,
                $candidateId,
                $recommendation,
                $limitReached,
                $generatedAt,
                $comparisons
            WHERE EXISTS (
                SELECT 1
                FROM memory_candidates
                WHERE user_id = $userId
                  AND id = $candidateId
                  AND status = 'pending'
            )
            ON CONFLICT (user_id, candidate_id)
            DO UPDATE SET
                recommendation = excluded.recommendation,
                comparison_limit_reached =
                    excluded.comparison_limit_reached,
                generated_at = excluded.generated_at,
                comparisons = excluded.comparisons
            WHERE excluded.generated_at >=
                memory_candidate_resolutions.generated_at;
            """;

        command.Parameters.AddWithValue(
            "$userId", resolution.UserId);

        command.Parameters.AddWithValue(
            "$candidateId",
            resolution.CandidateId.ToString());

        command.Parameters.AddWithValue(
            "$recommendation",
            resolution.Recommendation);

        command.Parameters.AddWithValue(
            "$limitReached",
            resolution.ComparisonLimitReached ? 1 : 0);

        command.Parameters.AddWithValue(
            "$generatedAt",
            resolution.GeneratedAt
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture));

        command.Parameters.AddWithValue(
            "$comparisons",
            JsonSerializer.Serialize(
                resolution.Comparisons,
                JsonOptions));

        return Task.FromResult(
            command.ExecuteNonQuery() == 1);
    }

    public Task<StoredMemoryResolution?> GetAsync(
        string userId,
        Guid candidateId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection =
            new SqliteConnection(_connectionString);

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT
                recommendation,
                comparison_limit_reached,
                generated_at,
                comparisons
            FROM memory_candidate_resolutions
            WHERE user_id = $userId
              AND candidate_id = $candidateId;
            """;

        command.Parameters.AddWithValue(
            "$userId", userId);

        command.Parameters.AddWithValue(
            "$candidateId", candidateId.ToString());

        using var reader = command.ExecuteReader();

        if (!reader.Read())
        {
            return Task.FromResult<StoredMemoryResolution?>(
                null);
        }

        var comparisons =
            JsonSerializer.Deserialize<
                StoredMemoryResolutionComparison[]>(
                    reader.GetString(3),
                    JsonOptions)
            ?? throw new InvalidDataException(
                "Invalid stored resolution comparisons.");

        var resolution = new StoredMemoryResolution(
            CandidateId: candidateId,
            UserId: userId,
            Recommendation: reader.GetString(0),
            ComparisonLimitReached: reader.GetInt32(1) == 1,

            GeneratedAt: DateTimeOffset.Parse(
                reader.GetString(2),
                CultureInfo.InvariantCulture),

            Comparisons: comparisons);

        return Task.FromResult<StoredMemoryResolution?>(
            resolution);
    }
}
