namespace FoxMem.Core.Models;

public sealed record OnlineProviderStatus(string Id, string Name, bool HasKey, bool On);

public sealed record OnlineSwitch(bool On);

/// <summary>
/// The most that FoxMem sends to an online model with one message, counting the earlier messages that go with it.
/// Tokens are estimated on this computer, so the provider's own count can differ.
/// </summary>
public sealed record OnlineSendLimit(int Tokens)
{
    public const int Default = 50_000;
    public static IReadOnlyList<int> Choices { get; } = [25_000, Default, 75_000, 100_000];
}
