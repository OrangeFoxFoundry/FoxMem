namespace FoxMem.Core.Models;

/// <summary>An online model's ID in FoxMem, such as "online:openai/model-name".</summary>
public sealed record OnlineModel(string Provider, string Name)
{
    // Local servers also use names such as "openai/gpt-oss-20b", so a provider name alone is not enough.
    private const string Prefix = "online:";

    public string ProviderName => OnlineProvider.GetName(Provider);

    /// <summary>
    /// Returns null for a local model. An incomplete online ID has an empty name, so it is refused, not sent to a
    /// local model.
    /// </summary>
    public static OnlineModel? Parse(string? id)
    {
        if (id is null || !id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = id[Prefix.Length..].Split('/', 2);
        return new OnlineModel(parts[0], parts.Length == 2 ? parts[1] : "");
    }

    /// <summary>
    /// Returns the next model if using it would send the chat to a provider that the previous model does not use.
    /// The user must agree to that first, because the whole chat is sent.
    /// </summary>
    public static OnlineModel? FindNewRecipient(string? previous, string? next) =>
        Parse(next) is { } online && Parse(previous)?.Provider != online.Provider ? online : null;

    public override string ToString() => $"{Prefix}{Provider}/{Name}";
}
