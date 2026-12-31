using FoxMem.Core.Models;

namespace FoxMem.Web.Contracts;

public sealed record ChatSessionDto(Guid Id, string Title, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record ChatMessageDto(int Sequence, string Role, string Content,
    DateTimeOffset CreatedAt, bool IsPartial, string? Model = null, TokenUseDto? Tokens = null,
    SentMemory[]? Memories = null);

/// <summary>
/// What a reply used, as reported by the provider. Output includes Reasoning. Cost is FoxMem's estimate in US dollars.
/// </summary>
public sealed record TokenUseDto(int Input, int Output, int? Reasoning = null, decimal? Cost = null);

public sealed record ChatSessionDetailDto(ChatSessionDto Session, ChatMessageDto[] Messages,
    ChatSummary? Summary = null);

/// <summary>
/// Asks the user what to do about a long chat. IsManual means that they chose to summarise it, so no message is waiting.
/// Error says why the last try failed.
/// </summary>
public sealed record SummaryOffer(bool IsManual, string? Error = null);

/// <summary>
/// Warns the user before an online model gets their memories. Without a local model, unrelated ones may be sent.
/// IsWaiting means that a message was held back because the local model is no longer loaded.
/// </summary>
public sealed record MemoryOffer(bool HasLocalModel, bool IsWaiting);

/// <summary>Price is only known for online models.</summary>
public sealed record ChatProviderModel(string Id, string? Name = null, OnlinePrice? Price = null)
{
    /// <summary>Names the model for a list. An online one also shows its provider, and whether it costs the least or most.</summary>
    public string Describe(IEnumerable<ChatProviderModel> models)
    {
        if (OnlineModel.Parse(Id) is not { } online)
        {
            return Name ?? Id;
        }

        var prices = models.Select(m => m.Price?.Output).OfType<decimal>().ToArray();
        var price = prices.Length < 2 || Price is null ? ""
            : Price.Output == prices.Min() ? ", lowest cost"
            : Price.Output == prices.Max() ? ", highest cost" : "";
        return $"{Name ?? online.Name} (Online: {online.ProviderName}{price})";
    }
}

public sealed record ChatModelList(ChatProviderModel[] Data);

/// <summary>Failed names the providers whose models could not be listed.</summary>
public sealed record OnlineModelsDto(ChatProviderModel[] Models, string[] Failed);

/// <summary>
/// Part of a reply. OmittedMessages counts the oldest messages that were not sent to the model.
/// IsThinking means the model sent reasoning, which is never shown or saved. Tokens is only sent by some providers.
/// Memories has the IDs of the memories that went to an online provider, and comes even if the reply then fails.
/// </summary>
public sealed record ChatReplyChunk(string Text, int OmittedMessages = 0, bool ReachedLimit = false,
    bool IsThinking = false, TokenUseDto? Tokens = null, Guid[]? Memories = null);

/// <summary>Nothing was sent, because this month's budget for online models is used up.</summary>
public sealed class OnlineBudgetException() : Exception("This month's budget is used up.");

/// <summary>Nothing was sent, because no local model could check the memories and the user has not agreed to that.</summary>
public sealed class OnlineMemoryException() : Exception("No local model can check the memories.");

/// <summary>The model could not reply. The message is safe to show.</summary>
public sealed class ChatReplyException(string message, bool discardReply = false) : Exception(message)
{
    /// <summary>Whether to throw away the part of the reply that arrived, because the model refused to finish it.</summary>
    public bool DiscardReply => discardReply;
}
