using System.Text.Json.Nodes;

namespace FoxMem.Providers.Abstractions;

/// <summary>
/// Sends chats to a company's servers. It is separate from <see cref="ILlmProvider"/> so that suggesting, reranking
/// and comparing memories cannot reach an online model by mistake. Only the chat gateway may use it.
/// </summary>
public interface IOnlineChatProvider
{
    /// <summary>The provider part of an <see cref="OnlineModel"/>, such as "openai".</summary>
    string Id { get; }

    /// <summary>
    /// Sends an OpenAI-style chat request and returns a response in the same style. Error responses must not contain
    /// the provider's own text, which could repeat part of the API key or the chat.
    /// </summary>
    Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default);
}
