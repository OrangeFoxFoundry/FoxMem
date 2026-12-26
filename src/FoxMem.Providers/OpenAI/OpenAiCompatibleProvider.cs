using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Providers.OpenAI;

public sealed class OpenAiCompatibleProvider : ILlmProvider
{
    private readonly HttpClient _httpClient;

    public OpenAiCompatibleProvider(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<HttpResponseMessage> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "models");

        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    public async Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(request)
        };

        return await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    // These two are llama-server extensions. /props sits beside /v1, not under it.
    public async Task<int?> GetContextSizeAsync(CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "../props");
        var props = await ReadOptionalAsync(message, cancellationToken);
        return ReadPositive((props?["default_generation_settings"] as JsonObject)?["n_ctx"]);
    }

    public async Task<int?> CountTokensAsync(JsonObject request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions/input_tokens")
        {
            Content = JsonContent.Create(request)
        };
        return ReadPositive((await ReadOptionalAsync(message, cancellationToken))?["input_tokens"]);
    }

    private async Task<JsonObject?> ReadOptionalAsync(HttpRequestMessage message, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await _httpClient.SendAsync(message, timeout.Token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token) as JsonObject
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private static int? ReadPositive(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<int>(out var number) && number > 0 ? number : null;
    }
}
