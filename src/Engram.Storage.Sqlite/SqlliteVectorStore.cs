using System.Globalization;
using Engram.Core.Abstractions;
using Engram.Core.Models;
using Microsoft.Data.Sqlite;
namespace Engram.Storage.Sqlite;

public sealed class SqliteVectorStore : IVectorStore
{
    private readonly string _connectionString;

    public SqliteVectorStore(string connectionString)
    {
        _connectionString =
            new SqliteConnectionStringBuilder(connectionString)
            {
                ForeignKeys = true
            }.ToString();

        SqliteSchema.Initialise(_connectionString);
    }

    public Task<bool> UpsertAsync(
        MemoryEmbedding embedding,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = VectorSerializer.Serialize(
            embedding.Vector);

        using var connection =
            new SqliteConnection(_connectionString);

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO memory_embeddings (
                user_id,
                memory_id,
                embedding_space_id,
                dimensions,
                vector,
                content_hash,
                created_at
            )
            SELECT
                $userId,
                $memoryId,
                $spaceId,
                $dimensions,
                $vector,
                $contentHash,
                $createdAt
            WHERE EXISTS (
                SELECT 1
                FROM memories
                WHERE user_id = $userId
                  AND id = $memoryId
            )
            ON CONFLICT (
                user_id,
                memory_id,
                embedding_space_id
            )
            DO UPDATE SET
                dimensions = excluded.dimensions,
                vector = excluded.vector,
                content_hash = excluded.content_hash,
                created_at = excluded.created_at;
            """;

        command.Parameters.AddWithValue(
            "$userId", embedding.UserId);

        command.Parameters.AddWithValue(
            "$memoryId", embedding.MemoryId.ToString());

        command.Parameters.AddWithValue(
            "$spaceId", embedding.SpaceId);

        command.Parameters.AddWithValue(
            "$dimensions", embedding.Dimensions);

        command.Parameters.Add(
            "$vector", SqliteType.Blob).Value = bytes;

        command.Parameters.AddWithValue(
            "$contentHash", embedding.ContentHash);

        command.Parameters.AddWithValue(
            "$createdAt",
            DateTimeOffset.UtcNow.ToString(
                "O", CultureInfo.InvariantCulture));

        var affectedRows = command.ExecuteNonQuery();

        return Task.FromResult(affectedRows > 0);
    }

    public Task<IReadOnlyList<MemoryEmbedding>> GetAllAsync(
        string userId,
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection =
            new SqliteConnection(_connectionString);

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT
                memory_id,
                content_hash,
                dimensions,
                vector
            FROM memory_embeddings
            WHERE user_id = $userId
              AND embedding_space_id = $spaceId;
            """;

        command.Parameters.AddWithValue(
            "$userId", userId);

        command.Parameters.AddWithValue(
            "$spaceId", spaceId);

        using var reader = command.ExecuteReader();

        var results = new List<MemoryEmbedding>();

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var memoryId = Guid.Parse(
                reader.GetString(0));

            var contentHash = reader.GetString(1);

            var dimensions = reader.GetInt32(2);

            var bytes = reader.GetFieldValue<byte[]>(3);

            var vector = VectorSerializer.Deserialize(
                bytes, dimensions);

            results.Add(new MemoryEmbedding(
                userId,
                memoryId,
                spaceId,
                contentHash,
                vector));
        }

        return Task.FromResult<
            IReadOnlyList<MemoryEmbedding>>(results);
    }
}