namespace FoxMem.Web.Contracts;

public sealed record ChatSessionDto(Guid Id, string Title, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record ChatMessageDto(int Sequence, string Role, string Content,
    DateTimeOffset CreatedAt, bool IsPartial, string? Model = null, TokenUseDto? Tokens = null);

/// <summary>What a reply used, as reported by the provider. Output includes Reasoning.</summary>
public sealed record TokenUseDto(int Input, int Output, int? Reasoning = null);

public sealed record ChatSessionDetailDto(ChatSessionDto Session, ChatMessageDto[] Messages);

public sealed record ChatProviderModel(string Id, string? Name = null);
public sealed record ChatModelList(ChatProviderModel[] Data);

/// <summary>Failed names the providers whose models could not be listed.</summary>
public sealed record OnlineModelsDto(ChatProviderModel[] Models, string[] Failed);

/// <summary>
/// Part of a reply. OmittedMessages counts the oldest messages that were not sent to the model.
/// IsThinking means the model sent reasoning, which is never shown or saved. Tokens is only sent by some providers.
/// </summary>
public sealed record ChatReplyChunk(string Text, int OmittedMessages = 0, bool ReachedLimit = false,
    bool IsThinking = false, TokenUseDto? Tokens = null);

/// <summary>The model could not reply. The message is safe to show.</summary>
public sealed class ChatReplyException(string message, bool discardReply = false) : Exception(message)
{
    /// <summary>Whether to throw away the part of the reply that arrived, because the model refused to finish it.</summary>
    public bool DiscardReply => discardReply;
}
