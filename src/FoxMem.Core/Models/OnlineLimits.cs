using System.Text;

namespace FoxMem.Core.Models;

/// <summary>
/// The user's limits for online models. SendTokens is the most to send with one message, counting the earlier messages
/// that go with it. MonthlyBudget is in US dollars, and null means no budget. ReuseMessages asks the provider to keep
/// the chat for a few minutes, so that sending it again costs less. LongChats says what happens near SendTokens.
/// </summary>
public sealed record OnlineLimits(int SendTokens = 50_000, decimal? MonthlyBudget = null, bool ReuseMessages = true,
    LongChatMode LongChats = LongChatMode.Ask)
{
    public const decimal MaxBudget = 10_000;
    /// <summary>
    /// The most that memories add to a message. Chats that send memories always keep this much free, so that the point
    /// where old messages are left out doesn't move with the size of the memories.
    /// </summary>
    public const int MemoryTokens = 2_000;
    public static IReadOnlyList<int> SendChoices { get; } = [25_000, 50_000, 75_000, 100_000];

    public bool IsValid => SendChoices.Contains(SendTokens) && MonthlyBudget is null or (>= 1 and <= MaxBudget) &&
        Enum.IsDefined(LongChats);

    /// <summary>
    /// Estimates a message's size. Claude uses about one token for every 2.5 letters of English, and counting bytes
    /// allows for other alphabets. Asking the provider to count would send it messages that may be left out.
    /// </summary>
    public static int EstimateTokens(string text) => 10 + Encoding.UTF8.GetByteCount(text) * 2 / 5;
}

/// <summary>
/// Spent is FoxMem's estimate for this month in US dollars. The provider's own bill can differ. AlwaysMemories has the
/// IDs of the providers that every chat sends memories to.
/// </summary>
public sealed record OnlineLimitStatus(OnlineLimits Limits, decimal Spent, IReadOnlyList<string>? AlwaysMemories = null);

/// <summary>What a model costs in US dollars for a million tokens.</summary>
public sealed record OnlinePrice(decimal Input, decimal Output);
