namespace FoxMem.Application.Memory;

public interface IMemoryExtractor
{
    Task<IReadOnlyList<MemoryCandidate>> ExtractAsync(
        string model,
        string userMessage,
        CancellationToken cancellationToken = default);
}
