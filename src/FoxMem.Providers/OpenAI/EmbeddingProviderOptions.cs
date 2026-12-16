namespace FoxMem.Providers.OpenAI;

public sealed record EmbeddingProviderOptions(
    string Model,
    string SpaceId,
    int Dimensions,
    string DocumentPrefix,
    string QueryPrefix);
