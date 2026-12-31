using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FoxMem.Core.Models;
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
    // Reasoning models think before they answer, and both count towards this. It still stops a model that loops.
    private const int MaxReplyTokens = 8192;
    // The API writes the message of these errors itself, so it is safe to show.
    private const string OnlineErrorType = "online_provider_error";

    public async Task<ChatSessionDto[]> ListAsync(CancellationToken ct = default) =>
        await ReadAsync<ChatSessionDto[]>(SessionsPath, ct);

    public Task<ChatSessionDetailDto> GetAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync<ChatSessionDetailDto>($"{SessionsPath}/{id}", ct);

    public async Task<ChatSessionDto> CreateAsync(string model, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(SessionsPath, new { model }, ct);
        return await ReadResponseAsync<ChatSessionDto>(response, ct);
    }

    /// <summary>Set confirmOnline once the user agrees that the chat may go to the new model's provider.</summary>
    public async Task ChangeModelAsync(Guid id, string previous, string model, bool confirmOnline = false)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SessionsPath}/{id}/model",
            new { previous, model, confirmOnline });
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
        string content, bool isPartial, string? model = null, TokenUseDto? tokens = null, Guid[]? memories = null,
        CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{SessionsPath}/{id}/messages",
            new { expectedCount, role, content, isPartial, model, tokens, memories }, ct);
        return await ReadResponseAsync<ChatMessageDto>(response, ct);
    }

    public async Task<ChatMessageDto> ReplaceReplyAsync(Guid id, DateTimeOffset previous, string? question,
        string content, bool isPartial, string? model = null, TokenUseDto? tokens = null, Guid[]? memories = null,
        CancellationToken ct = default)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SessionsPath}/{id}/reply",
            new { previous, question, content, isPartial, model, tokens, memories }, ct);
        return await ReadResponseAsync<ChatMessageDto>(response, ct);
    }

    /// <summary>
    /// Asks the chat model whether a new memory conflicts with existing ones. This is here because it may have to load
    /// the model first. Returns null when the check is not available.
    /// </summary>
    public async Task<MemoryComparisonReport?> CompareMemoryAsync(string model, string content, CancellationToken ct)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/memories/compare", new { model, content }, ct);
        return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
            ? null : await ReadResponseAsync<MemoryComparisonReport>(response, ct);
    }

    public async Task<ChatProviderModel[]> GetModelsAsync(CancellationToken ct = default)
    {
        var result = await ReadAsync<ChatModelList>("v1/models", ct);
        return (result.Data ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .DistinctBy(m => m.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Lists the models of each online provider that the user turned on.</summary>
    public Task<OnlineModelsDto> GetOnlineModelsAsync(CancellationToken ct = default) =>
        ReadAsync<OnlineModelsDto>("api/online/models", ct);

    public Task<OnlineLimitStatus> GetOnlineLimitsAsync(CancellationToken ct = default) =>
        ReadAsync<OnlineLimitStatus>("api/online/limits", ct);

    /// <summary>
    /// Asks the chat's online model to summarise its earlier messages. Set overBudget once the user agrees to go over
    /// this month's budget.
    /// </summary>
    public async Task<ChatSummary> SummariseAsync(Guid id, bool overBudget, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{SessionsPath}/{id}/summary");
        AllowOnline(request, overBudget);
        using var response = await _httpClient.SendAsync(request, ct);
        await ThrowOnlineErrorAsync(response, ct);
        return await ReadResponseAsync<ChatSummary>(response, ct);
    }

    public async Task CorrectSummaryAsync(Guid id, string corrections, CancellationToken ct = default)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SessionsPath}/{id}/summary/corrections",
            new { corrections }, ct);
        response.EnsureSuccessStatusCode();
    }

    // The web app's identity is proved by the web key, which Program.cs adds to every request. This only tells the API
    // whether the user has agreed to go over this month's budget.
    internal static void AllowOnline(HttpRequestMessage request, bool overBudget)
    {
        request.Headers.Add("X-FoxMem-Over-Budget", overBudget ? "true" : "false");
    }

    /// <summary>Throws an exception that explains why an online model could not be used, if the API said so.</summary>
    internal static async Task ThrowOnlineErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode && await ReadErrorAsync(response, ct) is { Type: not null } error)
        {
            throw CreateOnlineException(error) ?? new HttpRequestException(null, null, response.StatusCode);
        }
    }

    /// <summary>Returns null if the message may not be safe to show.</summary>
    private static Exception? CreateOnlineException((string? Type, string? Message) error) => error switch
    {
        ("online_budget_reached", _) => new OnlineBudgetException(),
        ("online_memories_unchecked", _) => new OnlineMemoryException(),
        (OnlineErrorType, { } message) => new ChatReplyException(message),
        _ => null
    };

    /// <summary>
    /// Set overBudget once the user agrees to go over this month's budget for online models. The messages must not
    /// include any that the summary covers. RetrieveMemory is for local models, and onlineMemories for online ones.
    /// </summary>
    public async IAsyncEnumerable<ChatReplyChunk> StreamAsync(string model, string modelName,
        IReadOnlyList<ChatMessageDto> messages, bool retrieveMemory, bool learnMemory, MemoryOutcome? outcome = null,
        ChatSummary? summary = null, bool overBudget = false,
        OnlineMemoryUse onlineMemories = OnlineMemoryUse.Off, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        var isOnline = OnlineModel.Parse(model) is not null;
        // Models do not reliably know their own name, and earlier replies may come from a different one.
        var identity = $"You are {modelName}, a language model used through FoxMem. " +
            "If the user asks which model you are, give this exact name, even if earlier replies gave another. " +
            "Otherwise do not mention it.\n\n" +
            "FoxMem can save memories when the user asks, but you cannot save them yourself. " +
            "Earlier replies such as \"Saved as a memory.\" came from FoxMem, so never write one. " +
            "Never say that you have saved something or will remember it, unless told below that FoxMem saved it.";
        if (outcome is not null)
        {
            identity += "\n\n" + outcome.Describe(includeText: !isOnline);
        }
        if (summary is not null)
        {
            identity += "\n\n" + summary.Describe();
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content })
                    .Prepend(new { role = "system", content = identity }),
                stream = true,
                max_tokens = MaxReplyTokens
            })
        };
        request.Headers.Add("X-FoxMem-Retrieve", retrieveMemory && !isOnline ? "true" : "false");
        request.Headers.Add("X-FoxMem-Learn", learnMemory && !isOnline ? "true" : "false");
        if (isOnline)
        {
            AllowOnline(request, overBudget);
            request.Headers.Add("X-FoxMem-Online-Memories", onlineMemories.ToString());
        }
        request.Headers.Add("X-FoxMem-Trim", "true");
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.Headers.TryGetValues("X-FoxMem-Memories", out var sent))
        {
            yield return new ChatReplyChunk("", Memories: string.Concat(sent).Split(',')
                .Select(id => Guid.TryParse(id, out var memory) ? memory : Guid.Empty).Where(id => id != Guid.Empty).ToArray());
        }

        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                throw new ChatReplyException("The last message is too long for the model's context size. " +
                    "Increase the context size on the Settings page and retry, or start a new chat.");
            }
            var (errorType, errorMessage) = await ReadErrorAsync(response, token);
            if (response.StatusCode == HttpStatusCode.BadRequest && errorType == "exceed_context_size_error")
            {
                throw new ChatReplyException("This conversation is too long for the model's context size. " +
                    "Increase the context size on the Settings page and retry, or start a new chat.");
            }

            if (isOnline && CreateOnlineException((errorType, errorMessage)) is { } problem)
            {
                throw problem;
            }

            // Do not expose arbitrary upstream error bodies in the UI.
            throw new HttpRequestException(
                $"Chat provider returned HTTP {(int)response.StatusCode}. Check the model, context size and service logs.",
                null, response.StatusCode);
        }

        if (response.Headers.TryGetValues("X-FoxMem-Omitted-Messages", out var values) &&
            int.TryParse(values.FirstOrDefault(), out var omitted) && omitted > 0)
        {
            yield return new ChatReplyChunk("", OmittedMessages: omitted);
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
                yield return new ChatReplyChunk(content.GetString() ?? "", ReachedLimit: ReachedLimit(choices[0]),
                    IsThinking: HasReasoning(message), Tokens: ReadTokens(json.RootElement, isOnline));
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
            if (root.TryGetProperty("error", out var error))
            {
                if (isOnline && ReadError(error) is (OnlineErrorType, { } message))
                {
                    throw new ChatReplyException(message);
                }

                throw new InvalidDataException("The chat provider reported a streaming error.");
            }
            // This often arrives last, in an event without choices.
            if (ReadTokens(root, isOnline) is { } tokens)
            {
                yield return new ChatReplyChunk("", Tokens: tokens);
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
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if (HasReasoning(delta))
                {
                    yield return new ChatReplyChunk("", IsThinking: true);
                }
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    yield return new ChatReplyChunk(content.GetString() ?? "");
                }
            }

            if (isOnline && choice.TryGetProperty("finish_reason", out var end) &&
                end.ValueKind == JsonValueKind.String && end.ValueEquals("content_filter"))
            {
                throw new ChatReplyException($"{modelName} declined to answer this, so FoxMem discarded the reply. " +
                    "Edit your message or choose another model. You may still be charged for it.", discardReply: true);
            }

            if (ReachedLimit(choice))
            {
                yield return new ChatReplyChunk("", ReachedLimit: true);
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

    private static bool ReachedLimit(JsonElement choice) =>
        choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
        reason.ValueEquals("length");

    // llama-server sends reasoning_content. Some other providers call it reasoning.
    private static bool HasReasoning(JsonElement message) =>
        HasText(message, "reasoning_content") || HasText(message, "reasoning");

    private static bool HasText(JsonElement message, string name) =>
        message.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String &&
        !text.ValueEquals("");

    private static TokenUseDto? ReadTokens(JsonElement root, bool isOnline)
    {
        if (!root.TryGetProperty("usage", out var usage) || ReadCount(usage, "prompt_tokens") is not { } input ||
            ReadCount(usage, "completion_tokens") is not { } output)
        {
            return null;
        }

        return new TokenUseDto(input, output, usage.TryGetProperty("completion_tokens_details", out var details)
            ? ReadCount(details, "reasoning_tokens") : null,
            isOnline && usage.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number &&
            cost.TryGetDecimal(out var dollars) && dollars >= 0 ? dollars : null);
    }

    private static int? ReadCount(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : null;

    private static async Task<(string? Type, string? Message)> ReadErrorAsync(HttpResponseMessage response,
        CancellationToken ct)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("error", out var error) ? ReadError(error) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static (string? Type, string? Message) ReadError(JsonElement error) =>
        error.ValueKind == JsonValueKind.Object ? (ReadText(error, "type"), ReadText(error, "message")) : default;

    private static string? ReadText(JsonElement item, string name) =>
        item.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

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
