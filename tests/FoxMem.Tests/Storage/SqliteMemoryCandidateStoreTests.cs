using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FoxMem.Tests.Storage;

public sealed class SqliteMemoryCandidateStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _connectionString;

    private readonly SqliteMemoryStore _memories;
    private readonly SqliteMemoryCandidateStore _candidates;

    public SqliteMemoryCandidateStoreTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "FoxMem.Tests",
            Guid.NewGuid().ToString());

        Directory.CreateDirectory(_directory);

        _connectionString =
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(
                    _directory, "foxmem.db"),

                ForeignKeys = true,
                Pooling = false
            }.ToString();

        _memories = new SqliteMemoryStore(_connectionString);

        _candidates = new SqliteMemoryCandidateStore(
            _connectionString);
    }

    private static StoredMemoryCandidate CreateCandidate(
        string userId = "local")
    {
        return new StoredMemoryCandidate(
            Guid.NewGuid(),
            userId,
            "equipment.3d_printer",
            "User owns a Creality Ender-3 V3.",
            "semantic",
            ["3d printing", "creality", "ender-3"],
            "I own a Creality Ender-3 V3.",
            0.8,
            CandidateStatus.Pending,
            DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AddAsync_PersistsPendingCandidate()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        Assert.True(
            await _candidates.AddAsync(candidate, ct));

        var loaded = await _candidates.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(loaded);
        Assert.Equal(CandidateStatus.Pending, loaded.Status);
        Assert.Equal(candidate.Evidence, loaded.Evidence);
        Assert.Equal(candidate.Tags, loaded.Tags);

        Assert.Empty(
            await _memories.GetAllAsync("local", ct));

        Assert.Empty(
            await _memories.SearchAsync("local", "Creality", 5, ct));
    }

    [Fact]
    public async Task AddAsync_PreventsIdenticalPendingCandidates()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.True(
            await _candidates.AddAsync(CreateCandidate(), ct));

        Assert.False(
            await _candidates.AddAsync(CreateCandidate(), ct));

        var results = await _candidates.ListAsync(
            "local", cancellationToken: ct);

        Assert.Single(results);
    }

    [Fact]
    public async Task ApproveAsync_PromotesAndIndexesMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        var result = await _candidates.ReviewAsync(
            "local", candidate.Id, true, ct);

        Assert.Equal(
            CandidateReviewResult.Approved, result);

        var memory = await _memories.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(memory);
        Assert.Equal(candidate.Content, memory.Content);
        Assert.Equal(MemoryType.Semantic, memory.Type);

        var reviewed = await _candidates.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(reviewed);
        Assert.Equal(CandidateStatus.Approved, reviewed.Status);
        Assert.NotNull(reviewed.ReviewedAt);

        var search = await _memories.SearchAsync(
            "local", "Creality", 5, ct);

        Assert.Single(search);
        Assert.Equal(candidate.Id, search[0].Memory.Id);
    }

    [Fact]
    public async Task ApproveAsync_CannotApproveTwice()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        Assert.Equal(
            CandidateReviewResult.Approved,
            await _candidates.ReviewAsync(
                "local", candidate.Id, true, ct));

        Assert.Equal(
            CandidateReviewResult.AlreadyReviewed,
            await _candidates.ReviewAsync(
                "local", candidate.Id, true, ct));

        Assert.Single(
            await _memories.GetAllAsync("local", ct));
    }

    [Fact]
    public async Task RejectAsync_DoesNotCreateMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        Assert.Equal(
            CandidateReviewResult.Rejected,
            await _candidates.ReviewAsync(
                "local", candidate.Id, false, ct));

        Assert.Empty(
            await _memories.GetAllAsync("local", ct));

        Assert.Empty(
            await _candidates.ListAsync(
                "local", cancellationToken: ct));

        var rejected = await _candidates.ListAsync(
            "local", CandidateStatus.Rejected, cancellationToken: ct);

        Assert.Single(rejected);
        Assert.NotNull(rejected[0].ReviewedAt);
    }

    [Fact]
    public async Task ApproveAsync_RejectsConflictingSubject()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = CreateCandidate();

        await _candidates.AddAsync(first, ct);

        await _candidates.ReviewAsync(
            "local", first.Id, true, ct);

        var second = CreateCandidate() with
        {
            Content = "User owns a Creality K1.",
            Evidence = "I now own a Creality K1."
        };

        Assert.True(
            await _candidates.AddAsync(second, ct));

        Assert.Equal(
            CandidateReviewResult.Conflict,
            await _candidates.ReviewAsync(
                "local", second.Id, true, ct));

        var memory = Assert.Single(
            await _memories.GetAllAsync("local", ct));

        Assert.Equal(first.Content, memory.Content);

        var pending = await _candidates.GetAsync(
            "local", second.Id, ct);

        Assert.NotNull(pending);
        Assert.Equal(CandidateStatus.Pending, pending.Status);
    }

    [Fact]
    public async Task CandidateStore_PreservesUserIsolation()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate("alice");

        await _candidates.AddAsync(candidate, ct);

        Assert.Null(
            await _candidates.GetAsync(
                "bob", candidate.Id, ct));

        Assert.Empty(
            await _candidates.ListAsync(
                "bob", cancellationToken: ct));

        Assert.Equal(
            CandidateReviewResult.NotFound,
            await _candidates.ReviewAsync(
                "bob", candidate.Id, true, ct));
    }

    [Fact]
    public async Task ApproveAsync_RollsBackOnFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        using (var connection =
               new SqliteConnection(_connectionString))
        {
            connection.Open();

            using var command = connection.CreateCommand();

            command.CommandText = """
                CREATE TRIGGER test_fail_review
                BEFORE UPDATE ON memory_candidates
                BEGIN
                    SELECT RAISE(ABORT, 'Simulated failure');
                END;
                """;

            command.ExecuteNonQuery();
        }

        await Assert.ThrowsAsync<SqliteException>(
            () => _candidates.ReviewAsync(
                "local", candidate.Id, true, ct));

        Assert.Empty(
            await _memories.GetAllAsync("local", ct));

        var stored = await _candidates.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(stored);
        Assert.Equal(CandidateStatus.Pending, stored.Status);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
