using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api;

/// <summary>Sends chats to OpenAI with its Responses API.</summary>
internal sealed class OpenAiChatProvider : IOnlineChatProvider
{
    private const string Host = "api.openai.com";
    // Each request can store up to four points in the chat to reuse from.
    private const int MaxReusePoints = 4;

    // Prices are from https://developers.openai.com/api/docs/pricing on 30 December 2026. They double for prompts over
    // 272,000 tokens, which is far more than FoxMem sends.
    private static readonly GptModel[] KnownModels =
    [
        new("gpt-6.3-astra", "GPT-6.3 Astra", Input: 8, CacheRead: 0.40m, Output: 40),
        new("gpt-6.2-sol", "GPT-6.2 Sol", Input: 2, CacheRead: 0.10m, Output: 10),
        new("gpt-6.1-terra", "GPT-6.1 Terra", Input: 1, CacheRead: 0.05m, Output: 5),
        new("gpt-6-luna", "GPT-6 Luna", Input: 0.10m, CacheRead: 0.01m, Output: 0.50m)
    ];

    private const string SpendingLimit =
        "Your OpenAI account has reached a spending or usage limit. Check your limits on the OpenAI Platform.";
    private const string NoCredit =
        "Your OpenAI API account has no credit left. Check your billing on the OpenAI Platform. ChatGPT " +
        "subscriptions are billed separately.";
    private const string Declined =
        "OpenAI declined this message. It may think the chat goes against its rules. Change the message, or start a " +
        "new chat.";
    private const string RateLimit =
        "OpenAI is limiting how much your account can send. Wait a minute, then retry. If this continues, check your " +
        "limits on the OpenAI Platform.";
    private const string ServerProblem = "OpenAI has a problem at its end. Wait a few minutes, then retry.";
    private const string WrongModel =
        "Your OpenAI API key can't use this model. Choose another model, or check what the key can use on the OpenAI " +
        "Platform.";

    /// <summary>
    /// OpenAI's error codes, from https://developers.openai.com/api/docs/guides/error-codes.
    /// </summary>
    private static readonly Dictionary<string, string> KnownErrors = new(StringComparer.Ordinal)
    {
        ["credit_balance_exhausted"] = NoCredit,
        ["insufficient_quota"] = NoCredit,
        ["organization_spend_limit_exceeded"] = SpendingLimit,
        ["project_spend_limit_exceeded"] = SpendingLimit,
        ["api_key_spend_limit_exceeded"] = SpendingLimit,
        ["organization_usage_limit_exceeded"] = SpendingLimit,
        ["model_not_found"] = WrongModel,
        ["context_length_exceeded"] = "This conversation is too long for OpenAI. Start a new chat.",
        ["invalid_prompt"] = Declined,
        ["bio_policy"] = Declined,
        ["misalignment_policy_violation"] = Declined,
        ["rate_limit_exceeded"] = RateLimit,
        ["slow_down"] = RateLimit,
        ["server_is_overloaded"] = "OpenAI is very busy. Wait a minute, then retry.",
        ["server_error"] = ServerProblem
    };

    private readonly HttpClient _http;
    private readonly OnlineAccess _access;
    private readonly OnlineSpending _spending;
    private readonly ILogger<OpenAiChatProvider> _logger;

    /// <summary>The network handler must not follow redirects.</summary>
    public OpenAiChatProvider(HttpMessageHandler network, OnlineAccess access, OnlineSpending spending,
        ILogger<OpenAiChatProvider> logger)
    {
        _http = new HttpClient(new FixedAddressHandler(Host, network)) { Timeout = Timeout.InfiniteTimeSpan };
        _access = access;
        _spending = spending;
        _logger = logger;
    }

    public OnlineProvider Provider => OnlineProvider.OpenAi;

    public async Task<IReadOnlyList<OnlineModelName>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, "models");
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(await ExplainAsync(response, cancellationToken));
            }

            var list = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var available = (list?["data"] as JsonArray ?? []).Select(m => OnlineChat.GetString(m?["id"])).ToHashSet();
            return KnownModels.Where(m => available.Contains(m.Id))
                .Select(m => new OnlineModelName(m.Id, m.Name, new OnlinePrice(m.Input, m.Output))).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new HttpRequestException(Explain(ex));
        }
    }

    public async Task<HttpResponseMessage> ChatAsync(JsonObject request, bool reuseMessages, string? memories = null,
        CancellationToken cancellationToken = default)
    {
        if (KnownModels.FirstOrDefault(m => m.Id == OnlineChat.GetString(request["model"])) is not { } model ||
            OnlineChat.ReadMessages(request, memories) is not { } messages)
        {
            return OnlineChat.CreateError("FoxMem can't send this chat to OpenAI.");
        }

        // Hold the most this reply could cost aside until it ends, so the budget cannot be passed twice at once.
        var prompt = OnlineChat.EstimatePrompt(messages, memories);
        var estimate = model.GetCost(new GptUse(prompt, 0, reuseMessages ? prompt : 0, OnlineChat.MaxReplyTokens));
        var reservation = _spending.Reserve(estimate);

        HttpResponseMessage? response = null;
        string error;
        try
        {
            using var message = CreateRequest(HttpMethod.Post, "responses");
            message.Content = JsonContent.Create(CreateBody(model.Id, messages, reuseMessages, memories));
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var pipe = new Pipe();
                _ = CopyReplyAsync(response, pipe.Writer, model, reservation, estimate, cancellationToken);
                return OnlineChat.CreateReply(pipe);
            }

            error = await ExplainAsync(response, cancellationToken);
        }
        catch (Exception ex)
        {
            response?.Dispose();
            OnlineChat.Settle(_spending, reservation, 0, _logger);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            return OnlineChat.CreateError(Explain(ex));
        }

        // OpenAI refused the request, so release the reservation without charging for it.
        response.Dispose();
        OnlineChat.Settle(_spending, reservation, 0, _logger);
        return OnlineChat.CreateError(error);
    }

    // The key is read for each request, so a changed or removed key applies straight away.
    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var key = _access.GetKey(Provider) ?? throw new InvalidOperationException("There is no API key.");
        var request = new HttpRequestMessage(method, $"https://{Host}/v1/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private static JsonObject CreateBody(string model, IReadOnlyList<(string Role, string Text)> messages,
        bool reuseMessages, string? memories)
    {
        var questions = messages.Count(m => m.Role == "user");
        var input = new JsonArray();
        var question = new JsonArray();
        foreach (var (role, text) in messages)
        {
            if (role != "user")
            {
                // OpenAI also has a separate "instructions" setting, but newer models always charge full price for it.
                input.Add(new JsonObject { ["role"] = role == "system" ? "developer" : role, ["content"] = text });
                continue;
            }

            var block = CreateText(text);
            if (reuseMessages && questions <= MaxReusePoints)
            {
                block["prompt_cache_breakpoint"] = new JsonObject { ["mode"] = "explicit" };
            }

            questions--;
            question = new JsonArray(block);
            input.Add(new JsonObject { ["role"] = role, ["content"] = question });
        }

        if (memories is not null)
        {
            // The next message sends this chat without these memories. OpenAI can only reuse what stays the same, so
            // what it keeps must end before them.
            question.Add(CreateText(memories));
        }

        return new JsonObject
        {
            ["model"] = model,
            ["input"] = input,
            ["max_output_tokens"] = OnlineChat.MaxReplyTokens,
            ["reasoning"] = new JsonObject { ["effort"] = "medium" },
            // OpenAI would otherwise keep each reply for at least 30 days so that apps can fetch it again.
            ["store"] = false,
            // Without this, OpenAI chooses what to keep for reuse, even if the user turned that off.
            ["prompt_cache_options"] = new JsonObject { ["mode"] = "explicit" },
            // A project's own setting could otherwise choose a faster service that costs more.
            ["service_tier"] = "default",
            ["stream"] = true
        };
    }

    private static JsonObject CreateText(string text) => new() { ["type"] = "input_text", ["text"] = text };

    /// <summary>Rewrites OpenAI's events in the style that the gateway and the chat page use.</summary>
    private async Task CopyReplyAsync(HttpResponseMessage response, PipeWriter writer, GptModel model, Guid reservation,
        decimal estimate, CancellationToken cancellationToken)
    {
        // OpenAI only says what a reply used when it ends, so a stopped reply is charged the full estimate.
        var cost = estimate;
        try
        {
            using (response)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var hasStarted = false;
                var hasText = false;
                var isRefused = false;
                await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
                {
                    var data = JsonNode.Parse(item.Data);
                    JsonObject? chunk = null;
                    switch (OnlineChat.GetString(data?["type"]))
                    {
                        case "response.output_item.added":
                            hasStarted = true;
                            chunk = OnlineChat.GetString(data!["item"]?["type"]) switch
                            {
                                "reasoning" => OnlineChat.CreateThinkingChunk(),
                                // A model can write a short update before its answer, as a separate message.
                                "message" when hasText => CreateTextChunk("\n\n"),
                                _ => null
                            };
                            break;
                        case "response.output_text.delta":
                            hasText = true;
                            chunk = CreateTextChunk(OnlineChat.GetString(data!["delta"]) ?? "");
                            break;
                        case "response.refusal.delta":
                            isRefused = true;
                            break;
                        case "response.completed" or "response.incomplete":
                            var reply = data!["response"];
                            var use = GptUse.Read(reply?["usage"]);
                            cost = use is null ? estimate : model.GetCost(use);
                            var reason = OnlineChat.GetString(reply?["incomplete_details"]?["reason"]);
                            await OnlineChat.WriteAsync(writer, OnlineChat.CreateLastChunk(
                                isRefused || reason == "content_filter" ? "content_filter"
                                    : OnlineChat.GetString(data["type"]) == "response.completed" ? "stop" : "length",
                                use?.Input ?? 0, use?.Output ?? 0, use?.Thinking, cost));
                            return;
                        case "response.failed" or "error":
                            cost = GptUse.Read(data!["response"]?["usage"]) is { } used ? model.GetCost(used)
                                : hasStarted ? estimate : 0;
                            // OpenAI documents "error" events both with and without a separate error object.
                            var details = data["response"]?["error"] ?? data["error"] ?? data;
                            await OnlineChat.WriteAsync(writer, OnlineChat.CreateErrorBody(
                                Explain((int?)GptUse.GetCount(data["status"]), FindCode(details))));
                            return;
                    }

                    if (chunk is not null && !await OnlineChat.WriteAsync(writer, chunk))
                    {
                        // The user stopped the reply, or closed the page.
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await OnlineChat.WriteAsync(writer, OnlineChat.CreateErrorBody(Explain(ex)));
        }
        finally
        {
            // This comes first, so that the chat page sees the new total as soon as the reply ends.
            OnlineChat.Settle(_spending, reservation, cost, _logger);
            await writer.CompleteAsync();
        }
    }

    private static JsonObject CreateTextChunk(string text) =>
        OnlineChat.CreateChunk(new JsonObject { ["content"] = text });

    private async Task<string> ExplainAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null;
        try
        {
            await response.Content.LoadIntoBufferAsync(64 * 1024, cancellationToken);
            code = FindCode((await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken))?["error"]);
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException or InvalidOperationException)
        {
            // The status is enough.
        }

        return Explain((int)response.StatusCode, code);
    }

    /// <summary>Returns the error's code, or its type if only that is one FoxMem can explain.</summary>
    private static string? FindCode(JsonNode? error)
    {
        if (error is not JsonObject)
        {
            return null;
        }

        var code = OnlineChat.GetString(error["code"]);
        var type = OnlineChat.GetString(error["type"]);
        return code is null || (!KnownErrors.ContainsKey(code) && type is not null && KnownErrors.ContainsKey(type))
            ? type : code;
    }

    /// <summary>
    /// Describes a problem in FoxMem's own words. OpenAI's text could repeat part of the key or the chat, so it is
    /// neither shown nor logged. The log only has the error's code, and only if it looks like one.
    /// </summary>
    private string Explain(int? status, string? code)
    {
        var known = code is null ? null : KnownErrors.GetValueOrDefault(code);
        var isCode = code is { Length: > 0 and <= 60 } && code.All(c => c is >= 'a' and <= 'z' or '_');
        _logger.LogWarning("OpenAI request failed (HTTP {StatusCode}, {ErrorCode}).", status,
            isCode ? code : "no readable code");
        return known ?? status switch
        {
            null => "OpenAI could not finish this reply. Retry the message.",
            401 => "OpenAI did not accept your API key. Add it again in the FoxMem launcher.",
            403 => "OpenAI doesn't allow this. Check your API key's permissions on the OpenAI Platform, and that " +
                "OpenAI supports your country.",
            404 => WrongModel,
            413 => KnownErrors["context_length_exceeded"],
            429 => RateLimit,
            >= 500 => ServerProblem,
            _ => "OpenAI rejected this request. Retry, or choose another model."
        };
    }

    private string Explain(Exception ex)
    {
        _logger.LogWarning("OpenAI request failed ({ErrorType}).", ex.GetType().Name);
        return ex is HttpRequestException ? "FoxMem can't reach OpenAI. Check your internet connection, then retry."
            : "OpenAI's reply was interrupted. Retry the message.";
    }

    /// <summary>Prices are in US dollars for a million tokens.</summary>
    private sealed record GptModel(string Id, string Name, decimal Input, decimal CacheRead, decimal Output)
    {
        // Storing messages for reuse costs a quarter more than sending them.
        public decimal GetCost(GptUse use) => (use.NewInput * Input + use.CacheWrite * Input * 1.25m +
            use.CacheRead * CacheRead + use.Output * Output) / 1_000_000;
    }

    /// <summary>Input includes the tokens that were read from or stored for reuse, and Output includes thinking.</summary>
    private sealed record GptUse(long Input, long CacheRead, long CacheWrite, long Output, long? Thinking = null)
    {
        public long NewInput => Math.Max(0, Input - CacheRead - CacheWrite);

        public static GptUse? Read(JsonNode? usage) => usage is not JsonObject ? null : new(
            GetCount(usage["input_tokens"]) ?? 0,
            GetCount(usage["input_tokens_details"]?["cached_tokens"]) ?? 0,
            GetCount(usage["input_tokens_details"]?["cache_write_tokens"]) ?? 0,
            GetCount(usage["output_tokens"]) ?? 0,
            GetCount(usage["output_tokens_details"]?["reasoning_tokens"]));

        public static long? GetCount(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<long>(out var count) ? count : null;
    }
}
