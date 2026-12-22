using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FoxMem.Tests.Storage;

public sealed class SqliteMemoryResolutionStoreTests
    : IDisposable
{
    private readonly string _directory;
    private readonly string _connectionString;

    private readonly SqliteMemoryCandidateStore _candidates;
    private readonly SqliteMemoryResolutionStore _resolutions;

    public SqliteMemoryResolutionStoreTests()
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

        // Initialise all database migrations.
        _ = new SqliteMemoryStore(_connectionString);

        _candidates = new SqliteMemoryCandidateStore(
            _connectionString);

        _resolutions = new SqliteMemoryResolutionStore(
            _connectionString);
    }

    private static StoredMemoryCandidate CreateCandidate()
    {
        return new StoredMemoryCandidate(
            Id: Guid.NewGuid(),
            UserId: "local",
            Subject: "equipment.graphics_card",
            Content: "User owns an RTX 4070.",
            Type: "semantic",
            Tags: ["gpu"],
            Evidence: "I own an RTX 4070.",
            Importance: 0.8,
            Status: CandidateStatus.Pending,
            CreatedAt: DateTimeOffset.UtcNow);
    }

    private static StoredMemoryResolution CreateResolution(
        StoredMemoryCandidate candidate)
    {
        return new StoredMemoryResolution(
            CandidateId: candidate.Id,
            UserId: candidate.UserId,
            Recommendation: "review_duplicate",
            ComparisonLimitReached: false,
            GeneratedAt: DateTimeOffset.UtcNow,
            Comparisons:
            [
                new StoredMemoryResolutionComparison(
                    Guid.NewGuid(),
                    MemoryRelationship.Duplicate)
            ]);
    }

    [Fact]
    public async Task SaveAsync_PersistsResolution()
    {
        var ct = TestContext.Current.CancellationToken;

        var candidate = CreateCandidate();

        Assert.True(
            await _candidates.AddAsync(candidate, ct));

        var resolution = CreateResolution(candidate);

        Assert.True(
            await _resolutions.SaveAsync(resolution, ct));

        // Construct a new store to verify persistence.
        var reopened = new SqliteMemoryResolutionStore(
            _connectionString);

        var loaded = await reopened.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(loaded);

        Assert.Equal(
            resolution.Recommendation,
            loaded.Recommendation);

        Assert.Equal(
            resolution.GeneratedAt,
            loaded.GeneratedAt);

        Assert.Equal(
            resolution.Comparisons.ToArray(),
            loaded.Comparisons.ToArray());

        var pending = await _candidates.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(pending);
        Assert.Equal(CandidateStatus.Pending, pending.Status);
    }

    [Fact]
    public async Task SaveAsync_ReplacesOlderResolution()
    {
        var ct = TestContext.Current.CancellationToken;

        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        var original = CreateResolution(candidate);

        var updated = original with
        {
            Recommendation = "review_conflict",
            GeneratedAt = original.GeneratedAt.AddSeconds(1),
            Comparisons =
            [
                new StoredMemoryResolutionComparison(
                    Guid.NewGuid(),
                    MemoryRelationship.Conflict)
            ]
        };

        Assert.True(
            await _resolutions.SaveAsync(original, ct));

        Assert.True(
            await _resolutions.SaveAsync(updated, ct));

        Assert.False(
            await _resolutions.SaveAsync(original, ct));

        var loaded = await _resolutions.GetAsync(
            "local", candidate.Id, ct);

        Assert.NotNull(loaded);

        Assert.Equal(
            "review_conflict",
            loaded.Recommendation);

        Assert.Equal(
            MemoryRelationship.Conflict,
            Assert.Single(loaded.Comparisons).Relationship);
    }

    [Fact]
    public async Task SaveAsync_RejectsReviewedCandidate()
    {
        var ct = TestContext.Current.CancellationToken;

        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        await _candidates.ReviewAsync(
            "local", candidate.Id, false, ct);

        Assert.False(
            await _resolutions.SaveAsync(
                CreateResolution(candidate), ct));

        Assert.Null(
            await _resolutions.GetAsync(
                "local", candidate.Id, ct));
    }

    [Fact]
    public async Task SaveAsync_RejectsMissingCandidate()
    {
        var ct = TestContext.Current.CancellationToken;

        var candidate = CreateCandidate();

        Assert.False(
            await _resolutions.SaveAsync(
                CreateResolution(candidate), ct));
    }

    [Fact]
    public async Task ResolutionStore_PreservesUserIsolation()
    {
        var ct = TestContext.Current.CancellationToken;

        var candidate = CreateCandidate();

        await _candidates.AddAsync(candidate, ct);

        var resolution = CreateResolution(candidate);

        Assert.True(
            await _resolutions.SaveAsync(resolution, ct));

        Assert.Null(
            await _resolutions.GetAsync(
                "another-user", candidate.Id, ct));

        Assert.False(
            await _resolutions.SaveAsync(
                resolution with
                {
                    UserId = "another-user"
                },
                ct));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
