using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FoxMem.Core.Models;
using FoxMem.Providers;

namespace FoxMem.Api;

/// <summary>What the online chat clients share: reading a chat request, and writing replies in the gateway's style.</summary>
internal static class OnlineChat
{
    /// <summary>The model's thinking and its answer both count towards this.</summary>
    public const int MaxReplyTokens = 25_000;

    /// <summary>
    /// Returns null if the request is not a text chat, or if there are memories and the last message is not the user's.
    /// Empty messages are left out, as providers can refuse them.
    /// </summary>
    public static IReadOnlyList<(string Role, string Text)>? ReadMessages(JsonObject request, string? memories)
    {
        if (request["messages"] is not JsonArray items)
        {
            return null;
        }

        var messages = new List<(string Role, string Text)>();
        foreach (var item in items)
        {
            if (item is not JsonObject message || GetString(message["content"]) is not { } text ||
                GetString(message["role"]) is not { } role || role is not ("system" or "user" or "assistant"))
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                messages.Add((role, text));
            }
        }

        var last = messages.LastOrDefault(m => m.Role != "system").Role;
        return last is null || (memories is not null && last != "user") ? null : messages;
    }

    public static int EstimatePrompt(IEnumerable<(string Role, string Text)> messages, string? memories) =>
        messages.Sum(m => OnlineLimits.EstimateTokens(m.Text)) +
        (memories is null ? 0 : OnlineLimits.EstimateTokens(memories));

    public static HttpResponseMessage CreateReply(Pipe pipe)
    {
        var content = new StreamContent(pipe.Reader.AsStream());
        content.Headers.ContentType = new("text/event-stream");
        return new HttpResponseMessage { Content = content };
    }

    public static JsonObject CreateChunk(JsonObject delta, string? finishReason = null) => new()
    {
        ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta, ["finish_reason"] = finishReason })
    };

    /// <summary>Tells the chat page that the model is thinking. Providers do not send the thinking itself.</summary>
    public static JsonObject CreateThinkingChunk() => CreateChunk(new JsonObject { ["reasoning_content"] = "..." });

    public static JsonObject CreateLastChunk(string? finishReason, long prompt, long reply, long? thinking, decimal cost)
    {
        var chunk = CreateChunk([], finishReason);
        chunk["usage"] = new JsonObject
        {
            ["prompt_tokens"] = prompt,
            ["completion_tokens"] = reply,
            ["completion_tokens_details"] = new JsonObject { ["reasoning_tokens"] = thinking },
            ["cost"] = cost
        };
        return chunk;
    }

    /// <summary>Waits for a whole reply, for work where a part of one is no use.</summary>
    public static async Task<OnlineReply> ReadReplyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        if (!response.IsSuccessStatusCode)
        {
            return OnlineReply.Failed(JsonNode.Parse(await reader.ReadToEndAsync(ct)));
        }

        var text = new StringBuilder();
        decimal? cost = null;
        string? reason = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = JsonNode.Parse(line[5..]);
            if (data?["error"] is not null)
            {
                return OnlineReply.Failed(data);
            }

            var choice = data?["choices"]?[0];
            text.Append(choice?["delta"]?["content"]?.GetValue<string>());
            reason = choice?["finish_reason"]?.GetValue<string>() ?? reason;
            cost = data?["usage"]?["cost"]?.GetValue<decimal>() ?? cost;
        }

        return new OnlineReply(text.ToString().Trim(), reason, cost);
    }

    // The API answers 502 because its own 401 means that FoxMem's key is wrong.
    public static HttpResponseMessage CreateError(string message) => new(HttpStatusCode.BadGateway)
    {
        Content = JsonContent.Create(CreateErrorBody(message))
    };

    public static JsonObject CreateErrorBody(string message) => new()
    {
        ["error"] = new JsonObject { ["message"] = message, ["type"] = "online_provider_error" }
    };

    /// <summary>Returns false when nobody is reading any more.</summary>
    public static async Task<bool> WriteAsync(PipeWriter writer, JsonObject data) =>
        !(await writer.WriteAsync(Encoding.UTF8.GetBytes($"data: {data.ToJsonString()}\n\n"))).IsCompleted;

    public static void Settle(OnlineSpending spending, Guid reservation, decimal cost, ILogger logger)
    {
        try
        {
            spending.Settle(reservation, cost);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The monthly total for online models could not be saved ({ErrorType}).",
                ex.GetType().Name);
        }
    }

    public static string? GetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>A whole reply, or the reason that there is none. Error is in FoxMem's own words, so it is safe to show.</summary>
internal sealed record OnlineReply(string Text, string? FinishReason, decimal? Cost, bool HasFailed = false,
    string? Error = null)
{
    // The providers' clients write these messages, not the providers.
    public static OnlineReply Failed(JsonNode? body) =>
        new("", null, null, HasFailed: true, body?["error"]?["message"]?.GetValue<string>());
}
