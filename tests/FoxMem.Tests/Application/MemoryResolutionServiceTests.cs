using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Xunit;

namespace FoxMem.Tests.Application;

public sealed class MemoryResolutionServiceTests
{
    private static Memory CreateMemory(string subject = "computer.gpu", string userId = "local")
    {
        return new Memory
        {
            UserId = userId,
            Subject = subject,
            Content = "User owns an RTX 4070.",
            Type = MemoryType.Semantic
        };
    }

    private static StoredMemoryCandidate CreateCandidate()
    {
        return new StoredMemoryCandidate(
            Id: Guid.NewGuid(),
            UserId: "local",
            Subject: "computer.gpu",
            Content: "User's graphics card is an RTX 4070.",
            Type: "semantic",
            Tags: ["gpu", "graphics card"],
            Evidence: "My graphics card is an RTX 4070.",
            Importance: 0.8,
            Status: CandidateStatus.Pending,
            CreatedAt: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ResolveAsync_PrioritisesAndDeduplicatesSubjectMatches()
    {
        var ct = TestContext.Current.CancellationToken;

        var matching = CreateMemory();
        var related = CreateMemory("equipment.graphics_card");

        var resolver = new StubResolver(_ => MemoryRelationship.Duplicate);

        var service = new MemoryResolutionService(
            new StubMemoryStore([matching, related]),
            new StubRetriever([related, matching]),
            resolver);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(ReviewRecommendation.Duplicate, report.Recommendation);
        Assert.Equal(2, report.Comparisons.Count);

        Assert.Equal(matching.Id, report.Comparisons[0].MemoryId);

        Assert.Equal(related.Id, report.Comparisons[1].MemoryId);

        Assert.Equal(2, resolver.Calls);
    }

    [Fact]
    public async Task ResolveAsync_FindsDifferentSubjectDuplicates()
    {
        var ct = TestContext.Current.CancellationToken;

        var existing = CreateMemory("possessions.graphics_card");

        var service = new MemoryResolutionService(
            new StubMemoryStore([existing]),
            new StubRetriever([existing]),
            new StubResolver(_ => MemoryRelationship.Duplicate));

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(ReviewRecommendation.Duplicate, report.Recommendation);
        Assert.Single(report.Comparisons);
    }

    [Fact]
    public async Task ResolveAsync_ConflictTakesPriorityOverDuplicate()
    {
        var ct = TestContext.Current.CancellationToken;

        var duplicate = CreateMemory();
        var conflict = CreateMemory();

        var resolver = new StubResolver(memory =>
            memory.Id == duplicate.Id
                ? MemoryRelationship.Duplicate
                : MemoryRelationship.Conflict);

        var service = new MemoryResolutionService(
            new StubMemoryStore([duplicate, conflict]),
            new StubRetriever([]),
            resolver);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(ReviewRecommendation.Conflict, report.Recommendation);
        Assert.Equal(2, report.Comparisons.Count);
    }

    [Fact]
    public async Task ResolveAsync_ExcludesExpiredAndForeignMemories()
    {
        var ct = TestContext.Current.CancellationToken;

        var valid = CreateMemory();

        var expired = CreateMemory() with
        {
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1)
        };

        var foreign = CreateMemory(userId: "another-user");

        var resolver = new StubResolver(_ => MemoryRelationship.Additional);

        var service = new MemoryResolutionService(
            new StubMemoryStore([valid, expired, foreign]),
            new StubRetriever([valid, expired, foreign]),
            resolver);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(ReviewRecommendation.Additional, report.Recommendation);

        var comparison = Assert.Single(report.Comparisons);

        Assert.Equal(valid.Id, comparison.MemoryId);
        Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public async Task ResolveAsync_RespectsComparisonLimit()
    {
        var ct = TestContext.Current.CancellationToken;

        var memories = Enumerable.Range(0, 5)
            .Select(_ => CreateMemory())
            .ToArray();

        var resolver = new StubResolver(_ => MemoryRelationship.Duplicate);

        var service = new MemoryResolutionService(
            new StubMemoryStore(memories),
            new StubRetriever([]),
            resolver,
            comparisonLimit: 2);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.True(report.ComparisonLimitReached);
        Assert.Equal(2, report.Comparisons.Count);
        Assert.Equal(2, resolver.Calls);

        Assert.Equal(ReviewRecommendation.Duplicate, report.Recommendation);
    }

    [Theory]
    // The search went on finding related memories, so there may be more.
    [InlineData("AAAAAAAA", ReviewRecommendation.Uncertain, true)]
    [InlineData("AUUUUUAU", ReviewRecommendation.Uncertain, true)]
    [InlineData("UUUUUU?U", ReviewRecommendation.Uncertain, true)]
    // A duplicate or conflict is advice enough, but the warning stays.
    [InlineData("DAAAAAAA", ReviewRecommendation.Duplicate, true)]
    [InlineData("CDAAAAAA", ReviewRecommendation.Conflict, true)]
    // The last three were unrelated, so the rest are not worth a warning.
    [InlineData("DUUUUUUU", ReviewRecommendation.Duplicate, false)]
    [InlineData("AAAAAUUU", ReviewRecommendation.Additional, false)]
    [InlineData("UUUUUUUU", ReviewRecommendation.New, false)]
    [InlineData("CUUUUUUU", ReviewRecommendation.Conflict, false)]
    [InlineData("?UUUUUUU", ReviewRecommendation.Uncertain, false)]
    public async Task ResolveAsync_OnlyCountsTheLimitWhileMemoriesAreRelated(
        string relationships, ReviewRecommendation expected, bool limitReached)
    {
        var ct = TestContext.Current.CancellationToken;

        var memories = Enumerable.Range(0, 20)
            .Select(index => CreateMemory($"related.{index}"))
            .ToArray();

        var resolver = new StubResolver(memory => relationships[Array.IndexOf(memories, memory)] switch
        {
            'A' => MemoryRelationship.Additional,
            'C' => MemoryRelationship.Conflict,
            'D' => MemoryRelationship.Duplicate,
            'U' => MemoryRelationship.Unrelated,
            _ => MemoryRelationship.Uncertain
        });

        var service = new MemoryResolutionService(
            new StubMemoryStore(memories),
            new StubRetriever(memories),
            resolver);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(8, report.Comparisons.Count);
        Assert.Equal(expected, report.Recommendation);
        Assert.Equal(limitReached, report.ComparisonLimitReached);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(9, true)]
    public async Task ResolveAsync_DoesNotTreatSubjectMatchesAsRanked(int subjectMatches, bool limitReached)
    {
        var ct = TestContext.Current.CancellationToken;

        var memories = Enumerable.Range(0, 20)
            .Select(index => index < subjectMatches ? CreateMemory() : CreateMemory($"related.{index}"))
            .ToArray();

        var service = new MemoryResolutionService(
            new StubMemoryStore(memories),
            new StubRetriever(memories),
            new StubResolver(_ => MemoryRelationship.Unrelated));

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(limitReached, report.ComparisonLimitReached);
        Assert.Equal(
            limitReached ? ReviewRecommendation.Uncertain : ReviewRecommendation.New,
            report.Recommendation);
    }

    [Fact]
    public async Task ResolveAsync_SkipsInferenceWhenNoMatchesExist()
    {
        var ct = TestContext.Current.CancellationToken;

        var resolver = new StubResolver(_ => MemoryRelationship.Unrelated);

        var service = new MemoryResolutionService(
            new StubMemoryStore([CreateMemory("education.spanish")]),
            new StubRetriever([]),
            resolver);

        var report = await service.ResolveAsync(CreateCandidate(), ct);

        Assert.Equal(ReviewRecommendation.New, report.Recommendation);
        Assert.Empty(report.Comparisons);
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public async Task ResolveAsync_RejectsInvalidResolverResult()
    {
        var ct = TestContext.Current.CancellationToken;

        var existing = CreateMemory();

        var resolver = new StubResolver(_ => (MemoryRelationship)999);

        var service = new MemoryResolutionService(
            new StubMemoryStore([existing]),
            new StubRetriever([existing]),
            resolver);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.ResolveAsync(CreateCandidate(), ct));
    }

    private sealed class StubResolver(Func<Memory, MemoryRelationship> classify)
        : IMemoryResolver
    {
        public int Calls { get; private set; }

        public Task<MemoryResolutionResult> ResolveAsync(
            Memory existing,
            StoredMemoryCandidate proposed,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(new MemoryResolutionResult(existing.Id, proposed.Id, classify(existing)));
        }
    }

    private sealed class StubRetriever(IReadOnlyList<Memory> memories)
        : IMemoryRetriever
    {
        public Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
            string userId,
            string query,
            int limit = 10,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<
                IReadOnlyList<MemorySearchResult>>(
                memories
                    .Take(limit)
                    .Select(memory => new MemorySearchResult(memory, 0.016))
                    .ToArray());
        }
    }

    private sealed class StubMemoryStore(IReadOnlyList<Memory> memories)
        : IMemoryStore
    {
        public Task<IReadOnlyList<Memory>> GetAllAsync(string userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(memories);
        }

        public Task<Memory?> GetAsync(string userId, Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(memories.FirstOrDefault(memory => memory.UserId == userId && memory.Id == id));
        }

        public Task UpsertAsync(Memory memory, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
