namespace FoxMem.Core.Abstractions;

public interface IEmbeddingProvider
{
    string SpaceId { get; }

    int Dimensions { get; }

    Task<float[]> EmbedAsync(
        string text,
        EmbeddingPurpose purpose,
        CancellationToken cancellationToken = default);
}
