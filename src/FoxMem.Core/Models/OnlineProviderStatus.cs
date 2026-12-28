namespace FoxMem.Core.Models;

public sealed record OnlineProviderStatus(string Id, string Name, bool HasKey, bool On);

public sealed record OnlineSwitch(bool On);
