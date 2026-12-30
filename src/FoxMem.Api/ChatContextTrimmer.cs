using System.Text.Json.Nodes;
using FoxMem.Core.Models;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api;

/// <summary>Leaves out the oldest exchanges when a conversation does not fit the model's context.</summary>
internal static class ChatContextTrimmer
{
    // Matches the limit that the web interface sends. It covers a reasoning model's thinking as well as its answer.
    private const int MaxReplyTokens = 8192;

    /// <summary>
    /// Removes messages from the request and returns how many, or null when the newest message cannot fit by itself.
    /// The request is left alone when the provider cannot report its context size or count tokens.
    /// </summary>
    public static async Task<int?> TrimAsync(JsonObject request, ILlmProvider provider, CancellationToken ct)
    {
        if (await provider.GetContextSizeAsync(ct) is not { } contextSize ||
            await provider.CountTokensAsync(request, ct) is not { } total)
        {
            return 0;
        }

        var budget = contextSize - Math.Min(MaxReplyTokens, contextSize / 4);
        if (total <= budget)
        {
            return 0;
        }

        var messages = request["messages"]!.AsArray();
        var first = GetText(messages[0], "role") == "system" ? 1 : 0;
        // Cutting only before a user message keeps each question with its reply.
        var cuts = Enumerable.Range(first, messages.Count - first)
            .Where(i => i > first && GetText(messages[i], "role") == "user").Select(i => i - first).ToArray();

        // Find the fewest messages to drop. The last cut keeps only the newest user message onwards.
        var low = 0;
        var high = cuts.Length - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (await provider.CountTokensAsync(Without(request, first, cuts[middle]), ct) is not { } count)
            {
                return 0;
            }

            if (count <= budget)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        var omitted = cuts.Length == 0 ? 0 : cuts[low];
        var trimmed = Without(request, first, omitted);
        if (await provider.CountTokensAsync(trimmed, ct) is not { } remaining)
        {
            return 0;
        }

        // A long newest message may use the reply reserve, but the model needs space for at least one token.
        if (remaining >= contextSize)
        {
            return null;
        }

        messages.RemoveRange(first, omitted);
        return omitted;
    }

    /// <summary>
    /// Keeps a chat with an online model within the user's limit. It removes messages in steps of a quarter of the
    /// limit, so that the start of the chat stays the same for a while. The provider can only reuse messages, which
    /// costs less, if the ones before them have not changed. Reserved is for text that is added to the request later.
    /// </summary>
    public static int? Trim(JsonObject request, int limit, int reserved = 0)
    {
        var messages = request["messages"]!.AsArray();
        var tokens = messages.Select(m => OnlineLimits.EstimateTokens(GetText(m, "content") ?? "")).ToArray();
        var excess = tokens.Sum() + reserved - limit;
        if (excess <= 0)
        {
            return 0;
        }

        var step = limit / 4;
        var target = (excess + step - 1) / step * step;
        var first = GetText(messages[0], "role") == "system" ? 1 : 0;
        var omitted = 0;
        var removed = 0;
        if (messages.Count == first)
        {
            return null;
        }

        for (var (i, sum) = (first + 1, tokens[first]); i < messages.Count && removed < target; sum += tokens[i++])
        {
            // Cutting only before a user message keeps each question with its reply.
            if (GetText(messages[i], "role") == "user")
            {
                (omitted, removed) = (i - first, sum);
            }
        }

        if (removed < excess)
        {
            return null;
        }

        messages.RemoveRange(first, omitted);
        return omitted;
    }

    private static JsonObject Without(JsonObject request, int start, int count)
    {
        var copy = request.DeepClone().AsObject();
        copy["messages"]!.AsArray().RemoveRange(start, count);
        return copy;
    }

    private static string? GetText(JsonNode? message, string name) =>
        message is JsonObject item && item[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : null;
}
