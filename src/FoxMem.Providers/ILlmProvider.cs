using System.Text.Json.Nodes;

namespace FoxMem.Providers.Abstractions;

/// <summary>
/// A chat model on this computer. The memory features use it, so it must never send anything online.
/// Online models use <see cref="IOnlineChatProvider"/>.
/// </summary>
public interface ILlmProvider
{
    Task<HttpResponseMessage> GetModelsAsync(CancellationToken cancellationToken = default);

    Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default);

    /// <summary>Returns the context size of the running model, or null when the provider does not report it.</summary>
    Task<int?> GetContextSizeAsync(CancellationToken cancellationToken = default) => Task.FromResult<int?>(null);

    /// <summary>Counts the tokens in a chat request's prompt, or returns null when the provider cannot.</summary>
    Task<int?> CountTokensAsync(JsonObject request, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(null);
}
