namespace FoxMem.Providers.Abstractions;

/// <summary>An online model's ID in FoxMem, such as "online:openai/model-name".</summary>
public sealed record OnlineModel(string Provider, string Name)
{
    // Local servers also use names such as "openai/gpt-oss-20b", so a provider name alone is not enough.
    private const string Prefix = "online:";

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

    public override string ToString() => $"{Prefix}{Provider}/{Name}";
}
