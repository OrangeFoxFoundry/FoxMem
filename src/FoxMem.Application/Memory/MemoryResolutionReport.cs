using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed record MemoryResolutionComparison(
    Guid MemoryId,
    string? Subject,
    string Content,
    MemoryRelationship Relationship);

public sealed record MemoryResolutionReport(
    Guid CandidateId,
    ReviewRecommendation Recommendation,
    IReadOnlyList<MemoryResolutionComparison> Comparisons,
    bool ComparisonLimitReached);
