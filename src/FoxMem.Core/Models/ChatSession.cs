namespace FoxMem.Core.Models;

public sealed record ChatSession(
    Guid Id, string Title, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record ChatMessage(
    int Sequence, string Role, string Content,
    DateTimeOffset CreatedAt, bool IsPartial);

public sealed record ChatSessionDetail(
    ChatSession Session, IReadOnlyList<ChatMessage> Messages);

public enum ChatAppendStatus
{
    Added,
    NotFound,
    Conflict
}

public sealed record ChatAppendResult(ChatAppendStatus Status, ChatMessage? Message = null);
