using System.Text;
using System.Text.Json.Nodes;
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
        return await provider.GetContextSizeAsync(ct) is { } contextSize
            ? await TrimAsync(request, contextSize - Math.Min(MaxReplyTokens, contextSize / 4), contextSize,
                chat => provider.CountTokensAsync(chat, ct))
            : 0;
    }

    /// <summary>
    /// Keeps a chat with an online model within the user's limit, which also limits what it costs. Tokens are
    /// estimated, because asking the provider to count them would send it the messages that are about to be left out.
    /// </summary>
    public static Task<int?> TrimAsync(JsonObject request, int limit) =>
        TrimAsync(request, limit, limit + 1, chat => Task.FromResult<int?>(EstimateTokens(chat)));

    // Claude uses about one token for every 2.5 letters of English. Counting bytes allows for other alphabets.
    private static int EstimateTokens(JsonObject request) => request["messages"]!.AsArray()
        .Sum(message => 10 + (message is JsonObject item && item["content"] is JsonValue content &&
            content.TryGetValue<string>(out var text) ? Encoding.UTF8.GetByteCount(text) * 2 / 5 : 0));

    private static async Task<int?> TrimAsync(JsonObject request, int budget, int contextSize,
        Func<JsonObject, Task<int?>> countAsync)
    {
        if (await countAsync(request) is not { } total)
        {
            return 0;
        }

        if (total <= budget)
        {
            return 0;
        }

        var messages = request["messages"]!.AsArray();
        var first = GetRole(messages[0]) == "system" ? 1 : 0;
        // Cutting only before a user message keeps each question with its reply.
        var cuts = Enumerable.Range(first, messages.Count - first)
            .Where(i => i > first && GetRole(messages[i]) == "user").Select(i => i - first).ToArray();

        // Find the fewest messages to drop. The last cut keeps only the newest user message onwards.
        var low = 0;
        var high = cuts.Length - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (await countAsync(Without(request, first, cuts[middle])) is not { } count)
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
        if (await countAsync(trimmed) is not { } remaining)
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

    private static JsonObject Without(JsonObject request, int start, int count)
    {
        var copy = request.DeepClone().AsObject();
        copy["messages"]!.AsArray().RemoveRange(start, count);
        return copy;
    }

    private static string? GetRole(JsonNode? message)
    {
        return message is JsonObject item && item["role"] is JsonValue value && value.TryGetValue<string>(out var role)
            ? role : null;
    }
}
