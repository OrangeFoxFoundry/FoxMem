using System.Text.Json.Nodes;

namespace Engram.Providers.Abstractions;

public interface ILlmProvider
{
    Task<HttpResponseMessage> GetModelsAsync(
        CancellationToken cancellationToken = default);

    Task<HttpResponseMessage> ChatAsync(
        JsonObject request,
        CancellationToken cancellationToken = default);
}