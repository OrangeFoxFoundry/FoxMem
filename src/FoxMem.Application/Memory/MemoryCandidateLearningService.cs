using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

public sealed class MemoryCandidateLearningService
{
    private readonly IGeneralMemoryExtractor _extractor;
    private readonly GeneralMemoryExtractionPolicy _policy;
    private readonly IMemoryCandidateStore _candidateStore;

    public MemoryCandidateLearningService(
        IGeneralMemoryExtractor extractor,
        GeneralMemoryExtractionPolicy policy,
        IMemoryCandidateStore candidateStore)
    {
        _extractor = extractor;
        _policy = policy;
        _candidateStore = candidateStore;
    }

    public async Task<IReadOnlyList<StoredMemoryCandidate>>
        ProposeAsync(
            string userId,
            string model,
            string userMessage,
            CancellationToken cancellationToken = default)
    {
        if (!_policy.CanProcess(userMessage))
        {
            return [];
        }

        var extracted = await _extractor.ExtractAsync(
            model,
            userMessage,
            cancellationToken);

        var saved = new List<StoredMemoryCandidate>();

        foreach (var candidate in extracted.Take(5))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var validated = _policy.Validate(
                userMessage,
                candidate);

            if (validated is null)
            {
                continue;
            }

            var stored = new StoredMemoryCandidate(
                Id: Guid.NewGuid(),
                UserId: userId,
                Subject: validated.Subject!,
                Content: validated.Content!,
                Type: validated.Type!,
                Tags: validated.Tags!.OfType<string>().ToArray(),
                Evidence: validated.Evidence!,
                Importance: validated.Importance!.Value,
                Status: CandidateStatus.Pending,
                CreatedAt: DateTimeOffset.UtcNow);

            var added = await _candidateStore.AddAsync(
                stored,
                cancellationToken);

            if (added)
            {
                saved.Add(stored);
            }
        }

        return saved;
    }

    public async Task<int> LearnAsync(
        string userId,
        string model,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        var saved = await ProposeAsync(
            userId,
            model,
            userMessage,
            cancellationToken);

        return saved.Count;
    }
}
