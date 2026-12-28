using System.Text.Json.Nodes;
using FoxMem.Core.Models;

namespace FoxMem.Providers.Abstractions;

/// <summary>
/// Sends chats to a company's servers. It is separate from <see cref="ILlmProvider"/> so that suggesting, reranking
/// and comparing memories cannot reach an online model by mistake. Only the chat gateway may send chats with it.
/// </summary>
public interface IOnlineChatProvider
{
    OnlineProvider Provider { get; }

    /// <summary>Lists the models that the saved key can use. Id is the provider's own name for the model.</summary>
    Task<IReadOnlyList<OnlineModelName>> GetModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends an OpenAI-style chat request and returns a response in the same style. Error responses must not contain
    /// the provider's own text, which could repeat part of the API key or the chat.
    /// </summary>
    Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default);
}

/// <summary>Price is null if FoxMem does not know it.</summary>
public sealed record OnlineModelName(string Id, string Name, OnlinePrice? Price = null);
