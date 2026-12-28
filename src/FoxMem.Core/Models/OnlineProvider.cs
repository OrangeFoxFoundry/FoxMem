namespace FoxMem.Core.Models;

/// <summary>A company that FoxMem can send chats to.</summary>
public sealed record OnlineProvider(string Id, string Name)
{
    public static readonly OnlineProvider OpenAi = new("openai", "OpenAI");
    public static readonly OnlineProvider Anthropic = new("anthropic", "Anthropic");

    /// <summary>
    /// The providers that chat works with. The launcher only asks for these keys, so add a provider here when its
    /// chat client is registered, not before.
    /// </summary>
    public static IReadOnlyList<OnlineProvider> Available { get; } = [Anthropic];

    public static string GetName(string id) =>
        new[] { OpenAi, Anthropic }.FirstOrDefault(p => p.Id == id)?.Name ?? "unknown provider";
}
