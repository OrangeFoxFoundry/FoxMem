namespace FoxMem.Core.Models;

public sealed record StoredMemoryResolutionComparison(
    Guid MemoryId,
    MemoryRelationship Relationship);

public sealed record StoredMemoryResolution(
    Guid CandidateId,
    string UserId,
    ReviewRecommendation Recommendation,
    bool ComparisonLimitReached,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<StoredMemoryResolutionComparison> Comparisons);
