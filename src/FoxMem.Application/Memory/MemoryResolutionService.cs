using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class MemoryResolutionService
{
    private readonly IMemoryStore _memoryStore;
    private readonly IMemoryRetriever _relatedMemoryRetriever;
    private readonly IMemoryResolver _resolver;
    private readonly int _comparisonLimit;

    public MemoryResolutionService(
        IMemoryStore memoryStore,
        IMemoryRetriever relatedMemoryRetriever,
        IMemoryResolver resolver,
        int comparisonLimit = 8)
    {
        _memoryStore = memoryStore;
        _relatedMemoryRetriever = relatedMemoryRetriever;
        _resolver = resolver;
        _comparisonLimit = comparisonLimit;
    }

    public async Task<MemoryResolutionReport> ResolveAsync(
        StoredMemoryCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        cancellationToken.ThrowIfCancellationRequested();

        if (candidate.Status != CandidateStatus.Pending)
        {
            throw new InvalidOperationException(
                "Only pending candidates can be resolved.");
        }

        var now = DateTimeOffset.UtcNow;
        var limit = Math.Clamp(_comparisonLimit, 1, 20);

        var memories = await _memoryStore.GetAllAsync(
            candidate.UserId,
            cancellationToken);

        // Work from a snapshot of active, same-user memories.
        var activeMemories = memories
            .Where(memory =>
                string.Equals(
                    memory.UserId,
                    candidate.UserId,
                    StringComparison.Ordinal) &&
                !memory.IsExpired(now))
            .ToDictionary(memory => memory.Id);

        if (activeMemories.Count == 0)
        {
            return new MemoryResolutionReport(
                candidate.Id,
                "review_new",
                [],
                false);
        }

        // Same-subject memories always receive priority.
        var subjectMatches = activeMemories.Values
            .Where(memory =>
                string.Equals(
                    memory.Subject,
                    candidate.Subject,
                    StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(memory => memory.UpdatedAt)
            .ThenBy(memory => memory.Id)
            .Select(memory => memory.Id);

        // Discover related memories under different subjects.
        var related = await _relatedMemoryRetriever.SearchAsync(
            candidate.UserId,
            candidate.Content,
            limit: 20,
            cancellationToken: cancellationToken);

        var comparisonIds = subjectMatches
            .Concat(related.Select(result => result.Memory.Id))
            .Where(activeMemories.ContainsKey)
            .Distinct()
            .ToArray();

        var limitReached = comparisonIds.Length > limit;

        var comparisons =
            new List<MemoryResolutionComparison>();

        foreach (var id in comparisonIds.Take(limit))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = activeMemories[id];

            var result = await _resolver.ResolveAsync(
                existing,
                candidate,
                cancellationToken);

            // Validate the resolver contract.
            if (result.ExistingMemoryId != existing.Id ||
                result.CandidateId != candidate.Id ||
                !Enum.IsDefined(result.Relationship))
            {
                throw new InvalidDataException(
                    "Memory resolver returned an invalid result.");
            }

            comparisons.Add(new MemoryResolutionComparison(
                existing.Id,
                existing.Subject,
                existing.Content,
                result.Relationship));
        }

        return new MemoryResolutionReport(
            CandidateId: candidate.Id,
            Recommendation: Recommend(
                comparisons,
                limitReached),
            Comparisons: comparisons,
            ComparisonLimitReached: limitReached);
    }

    private static string Recommend(IReadOnlyList<MemoryResolutionComparison> comparisons, bool limitReached)
    {
        if (comparisons.Any(comparison =>
                comparison.Relationship ==
                MemoryRelationship.Conflict))
        {
            return "review_conflict";
        }

        if (limitReached ||
            comparisons.Any(comparison =>
                comparison.Relationship ==
                MemoryRelationship.Uncertain))
        {
            return "review_uncertain";
        }

        if (comparisons.Any(comparison =>
                comparison.Relationship ==
                MemoryRelationship.Duplicate))
        {
            return "review_duplicate";
        }

        if (comparisons.Any(comparison =>
                comparison.Relationship ==
                MemoryRelationship.Additional))
        {
            return "review_additional";
        }

        return "review_new";
    }
}
