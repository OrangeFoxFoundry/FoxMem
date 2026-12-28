namespace FoxMem.Core.Models;

public sealed record ChatSession(
    Guid Id, string Title, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Model and Tokens are null when they are not known, which includes everything saved by older versions.</summary>
public sealed record ChatMessage(int Sequence, string Role, string Content, DateTimeOffset CreatedAt, bool IsPartial,
    string? Model = null, TokenUse? Tokens = null);

/// <summary>
/// What a reply used, as reported by the provider. Output includes Reasoning. Cost is FoxMem's estimate in US dollars.
/// </summary>
public sealed record TokenUse(int Input, int Output, int? Reasoning = null, decimal? Cost = null);

/// <summary>Which model wrote a reply and what it used.</summary>
public sealed record ReplyDetails(string? Model, TokenUse? Tokens);

public sealed record ChatSessionDetail(ChatSession Session, IReadOnlyList<ChatMessage> Messages,
    ChatSummary? Summary = null);

public enum ChatAppendStatus
{
    Added,
    NotFound,
    Conflict
}

public sealed record ChatAppendResult(ChatAppendStatus Status, ChatMessage? Message = null);
