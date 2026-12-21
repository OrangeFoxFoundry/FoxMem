public sealed record MemoryCandidateDto(
    Guid Id,
    string Subject,
    string Content,
    string Status,
    DateTimeOffset CreatedAt);
