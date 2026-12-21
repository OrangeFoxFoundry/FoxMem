namespace FoxMem.Application.Memory;

public sealed class EmbeddingUnavailableException : Exception
{
    public EmbeddingUnavailableException(Exception innerException)
        : base("The embedding provider is unavailable.", innerException)
    {
    }
}
