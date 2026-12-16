namespace FoxMem.Providers.OpenAI;

public sealed record MemoryRerankerOptions(
    string Model,
    bool? EnableThinking = null);
