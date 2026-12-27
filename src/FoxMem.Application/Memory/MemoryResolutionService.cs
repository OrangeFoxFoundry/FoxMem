using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class MemoryResolutionService
{
    // One unrelated result could be a slip by the model or the search, so a short run is needed.
    private const int UnrelatedRunLength = 3;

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
        if (candidate.Status != CandidateStatus.Pending)
        {
            throw new InvalidOperationException("Only pending candidates can be resolved.");
        }

        var now = DateTimeOffset.UtcNow;

        var memories = await _memoryStore.GetAllAsync(candidate.UserId, cancellationToken);

        var activeMemories = memories
            .Where(memory => string.Equals(memory.UserId, candidate.UserId, StringComparison.Ordinal) &&
                !memory.IsExpired(now))
            .ToDictionary(memory => memory.Id);

        if (activeMemories.Count == 0)
        {
            return new MemoryResolutionReport(candidate.Id, ReviewRecommendation.New, [], false);
        }

        var subjectMatches = activeMemories.Values
            .Where(memory => string.Equals(memory.Subject, candidate.Subject, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(memory => memory.UpdatedAt)
            .ThenBy(memory => memory.Id)
            .Select(memory => memory.Id)
            .ToArray();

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

        var comparisons = new List<MemoryResolutionComparison>();

        foreach (var id in comparisonIds.Take(_comparisonLimit))
        {
            var existing = activeMemories[id];

            var result = await _resolver.ResolveAsync(existing, candidate, cancellationToken);

            if (result.ExistingMemoryId != existing.Id ||
                result.CandidateId != candidate.Id ||
                !Enum.IsDefined(result.Relationship))
            {
                throw new InvalidDataException("Memory resolver returned an invalid result.");
            }

            comparisons.Add(new MemoryResolutionComparison(
                existing.Id,
                existing.Subject,
                existing.Content,
                result.Relationship));
        }

        var limitReached = comparisonIds.Length > _comparisonLimit &&
            !HasComparedAllRelated(comparisons, subjectMatches.Length);

        return new MemoryResolutionReport(
            CandidateId: candidate.Id,
            Recommendation: Recommend(comparisons, limitReached),
            Comparisons: comparisons,
            ComparisonLimitReached: limitReached);
    }

    /// <summary>
    /// Search ranks the closest memories first but returns distant ones too. Once the last few compared are unrelated,
    /// those left out are unlikely to matter. This says nothing about subject matches, which are not ranked by closeness.
    /// </summary>
    private static bool HasComparedAllRelated(
        IReadOnlyList<MemoryResolutionComparison> comparisons, int subjectMatchCount)
    {
        return comparisons.Count - subjectMatchCount >= UnrelatedRunLength &&
            comparisons
                .TakeLast(UnrelatedRunLength)
                .All(comparison => comparison.Relationship == MemoryRelationship.Unrelated);
    }

    private static ReviewRecommendation Recommend(
        IReadOnlyList<MemoryResolutionComparison> comparisons, bool limitReached)
    {
        if (comparisons.Any(comparison => comparison.Relationship == MemoryRelationship.Conflict))
        {
            return ReviewRecommendation.Conflict;
        }

        if (comparisons.Any(comparison => comparison.Relationship == MemoryRelationship.Uncertain))
        {
            return ReviewRecommendation.Uncertain;
        }

        // Comparing more memories could not undo a duplicate. The report still says when the limit was reached.
        if (comparisons.Any(comparison => comparison.Relationship == MemoryRelationship.Duplicate))
        {
            return ReviewRecommendation.Duplicate;
        }

        if (limitReached)
        {
            return ReviewRecommendation.Uncertain;
        }

        if (comparisons.Any(comparison => comparison.Relationship == MemoryRelationship.Additional))
        {
            return ReviewRecommendation.Additional;
        }

        return ReviewRecommendation.New;
    }
}
