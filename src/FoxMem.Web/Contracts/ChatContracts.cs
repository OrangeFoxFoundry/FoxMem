namespace FoxMem.Web.Contracts;

public sealed record ChatSessionDto(Guid Id, string Title, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record ChatMessageDto(int Sequence, string Role, string Content,
    DateTimeOffset CreatedAt, bool IsPartial);

public sealed record ChatSessionDetailDto(ChatSessionDto Session, ChatMessageDto[] Messages);

public sealed record ChatProviderModel(string Id, string? Name = null);
public sealed record ChatModelList(ChatProviderModel[] Data);
