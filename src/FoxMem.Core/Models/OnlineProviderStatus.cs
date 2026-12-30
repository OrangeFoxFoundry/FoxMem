namespace FoxMem.Core.Models;

/// <summary>AlwaysMemories means that every chat with this provider sends memories, without asking.</summary>
public sealed record OnlineProviderStatus(string Id, string Name, bool HasKey, bool On, bool AlwaysMemories = false);

public sealed record OnlineSwitch(bool On);
