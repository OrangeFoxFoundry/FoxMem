namespace FoxMem.Core.Models;

public sealed record Memory
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string UserId { get; init; }

    public required string Content { get; init; }

    public required MemoryType Type { get; init; }

    public string? Subject { get; init; }

    public string[] Tags { get; init; } = [];

    public double Importance { get; init; } = 0.5;

    public double Confidence { get; init; } = 1.0;

    public bool IsPinned { get; init; }

    public string? SourceConversationId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public DateTimeOffset? ExpiresAt { get; init; }

    public bool IsExpired(DateTimeOffset now)
        => ExpiresAt is { } expiry && expiry <= now;
}
