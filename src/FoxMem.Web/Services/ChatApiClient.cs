using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FoxMem.Web.Contracts;

namespace FoxMem.Web.Services;

public sealed class ChatApiClient
{
    private readonly HttpClient _httpClient;

    public ChatApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    private const string SessionsPath = "api/chat-sessions";

    public async Task<ChatSessionDto[]> ListAsync(CancellationToken ct = default) =>
        await ReadAsync<ChatSessionDto[]>(SessionsPath, ct);

    public Task<ChatSessionDetailDto> GetAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync<ChatSessionDetailDto>($"{SessionsPath}/{id}", ct);

    public async Task<ChatSessionDto> CreateAsync(string model, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(SessionsPath, new { model }, ct);
        return await ReadResponseAsync<ChatSessionDto>(response, ct);
    }

    public async Task ChangeModelAsync(Guid id, string previous, string model)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SessionsPath}/{id}/model", new { previous, model });
        response.EnsureSuccessStatusCode();
    }

    public async Task RenameAsync(Guid id, string title, CancellationToken ct = default)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SessionsPath}/{id}", new { title }, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        using var response = await _httpClient.DeleteAsync($"{SessionsPath}/{id}", ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<ChatMessageDto> AppendAsync(Guid id, int expectedCount, string role,
        string content, bool isPartial, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{SessionsPath}/{id}/messages",
            new { expectedCount, role, content, isPartial }, ct);
        return await ReadResponseAsync<ChatMessageDto>(response, ct);
    }

    public async Task<ChatProviderModel[]> GetModelsAsync(CancellationToken ct = default)
    {
        var result = await ReadAsync<ChatModelList>("v1/models", ct);
        return (result.Data ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .DistinctBy(m => m.Id, StringComparer.Ordinal).ToArray();
    }

    public async IAsyncEnumerable<string> StreamAsync(string model, string modelName,
        IReadOnlyList<ChatMessageDto> messages, bool retrieveMemory, bool learnMemory,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        // Models do not reliably know their own name, and earlier replies may come from a different one.
        var identity = $"You are {modelName}, a language model used through FoxMem. " +
            "If the user asks which model you are, give this exact name, even if earlier replies gave another. " +
            "Otherwise do not mention it.";
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content })
                    .Prepend(new { role = "system", content = identity }),
                stream = true,
                max_tokens = 2048
            })
        };
        request.Headers.Add("X-FoxMem-Retrieve", retrieveMemory ? "true" : "false");
        request.Headers.Add("X-FoxMem-Learn", learnMemory ? "true" : "false");
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
        {
            // Do not expose arbitrary upstream error bodies in the UI.
            throw new HttpRequestException(
                $"Chat provider returned HTTP {(int)response.StatusCode}. Check the model, context size and service logs.",
                null, response.StatusCode);
        }

        // Some compatible providers return a single JSON completion despite stream=true.
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
                choices[0].ValueKind == JsonValueKind.Object &&
                choices[0].TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.Object &&
                message.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                yield return content.GetString() ?? "";
                yield break;
            }
            throw new InvalidDataException("The provider returned no text completion.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(stream);
        var finished = false;
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line[5..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (data == "[DONE]")
            {
                yield break;
            }

            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Invalid stream event.");
            }
            if (root.TryGetProperty("error", out _))
            {
                throw new InvalidDataException("The chat provider reported a streaming error.");
            }
            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                continue;
            }

            var choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Invalid stream choice.");
            }
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                delta.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                yield return content.GetString() ?? "";
            }

            if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
            {
                finished = true;
            }
        }

        if (!finished)
        {
            throw new IOException("The response stream ended before completion.");
        }
    }

    private async Task<T> ReadAsync<T>(string path, CancellationToken ct) where T : class =>
        await _httpClient.GetFromJsonAsync<T>(path, ct)
            ?? throw new InvalidDataException("The API returned an empty response.");

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
            ?? throw new InvalidDataException("The API returned an empty response.");
    }
}
