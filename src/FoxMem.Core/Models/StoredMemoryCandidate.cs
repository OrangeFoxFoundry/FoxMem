namespace FoxMem.Core.Models;

public sealed record StoredMemoryCandidate(
    Guid Id,
    string UserId,
    string Subject,
    string Content,
    string Type,
    string[] Tags,
    string Evidence,
    double Importance,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt = null);

public enum CandidateReviewResult
{
    Approved,
    Rejected,
    NotFound,
    AlreadyReviewed,
    Conflict
}
