namespace FoxMem.Providers.OpenAI;

public sealed record MemoryResolverOptions(
    string Model,
    bool? EnableThinking = null);
