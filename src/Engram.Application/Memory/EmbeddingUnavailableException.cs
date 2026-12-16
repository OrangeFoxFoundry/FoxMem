namespace Engram.Application.Memory;

public sealed class EmbeddingUnavailableException(
    Exception innerException)
    : Exception(
        "The embedding provider is unavailable.",
        innerException);