namespace FoxMem.Application.Memory;

public interface IGeneralMemoryExtractor
{
    Task<IReadOnlyList<GeneralMemoryCandidate>> ExtractAsync(
        string model,
        string userMessage,
        CancellationToken cancellationToken = default);
}
