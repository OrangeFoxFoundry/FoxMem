using FoxMem.Core.Models;

namespace FoxMem.Web.Contracts;

public sealed record MemoryDto(
    Guid Id,
    string? Subject,
    string Content,
    string Type,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    string[]? Tags = null,
    double Importance = 0.5,
    double Confidence = 1.0,
    bool IsPinned = false,
    DateTimeOffset? CreatedAt = null,
    string? SourceConversationId = null);

/// <summary>What FoxMem already holds that is close to a new memory.</summary>
public sealed record SimilarMemoriesDto(MemoryDto? SameText, MemoryDto[] Similar, bool MentionsSecret);

public sealed record MemoryComparisonDto(Guid MemoryId, string Content, MemoryRelationship Relationship);

public sealed record MemoryComparisonReport(MemoryComparisonDto[] Comparisons, bool ComparisonLimitReached);

public sealed record MemoryCandidateDto(
    Guid Id,
    string Subject,
    string Content,
    CandidateStatus Status,
    DateTimeOffset CreatedAt);

public sealed record CandidateListResponse(MemoryCandidateDto[] Candidates, int Count);
