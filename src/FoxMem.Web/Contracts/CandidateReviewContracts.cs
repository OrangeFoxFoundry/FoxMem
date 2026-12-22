using FoxMem.Core.Models;

namespace FoxMem.Web.Contracts;

public sealed record CandidateReviewItem(
    Guid Id,
    string Subject,
    string Content,
    string Type,
    string[] Tags,
    string Evidence,
    double Importance,
    CandidateStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt);

public sealed record CandidateReviewList(CandidateReviewItem[] Candidates, int Count);

public sealed record CandidateReviewOutcome(CandidateStatus Status, Guid? MemoryId, Guid? CandidateId);

public sealed record CandidateComparison(
    Guid MemoryId,
    MemoryRelationship Relationship,
    string? Subject = null,
    string? Content = null);

public sealed record CandidateResolutionReport(
    Guid CandidateId,
    ReviewRecommendation Recommendation,
    bool ComparisonLimitReached,
    DateTimeOffset GeneratedAt,
    int Compared,
    CandidateComparison[] Comparisons,
    bool Persisted);

public sealed record CandidateComparedMemory(Guid Id, string? Subject, string Content);
