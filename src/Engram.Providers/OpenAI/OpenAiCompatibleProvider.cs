using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Engram.Providers.Abstractions;

namespace Engram.Providers.OpenAI;

public sealed class OpenAiCompatibleProvider(
    HttpClient httpClient) : ILlmProvider
{
    public async Task<HttpResponseMessage> GetModelsAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "models");

        return await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }

    public async Task<HttpResponseMessage> ChatAsync(
        JsonObject request,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "chat/completions")
        {
            Content = JsonContent.Create(request)
        };

        return await httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }
}