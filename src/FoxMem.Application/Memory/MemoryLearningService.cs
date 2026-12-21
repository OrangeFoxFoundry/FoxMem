using FoxMem.Core.Abstractions;

namespace FoxMem.Application.Memory;

public sealed class MemoryLearningService
{
    private readonly IMemoryExtractor _extractor;
    private readonly MemoryExtractionPolicy _policy;
    private readonly IMemoryStore _store;

    public MemoryLearningService(IMemoryExtractor extractor, MemoryExtractionPolicy policy, IMemoryStore store)
    {
        _extractor = extractor;
        _policy = policy;
        _store = store;
    }

    public async Task<int> LearnAsync(
        string userId,
        string model,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return 0;
        }

        var candidates = await _extractor.ExtractAsync(
            model,
            userMessage,
            cancellationToken);

        if (candidates.Count == 0)
        {
            return 0;
        }

        var existingMemories = (
            await _store.GetAllAsync(
                userId,
                cancellationToken))
            .ToList();

        var savedCount = 0;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var memory = _policy.Validate(
                userId,
                userMessage,
                candidate);

            if (memory is null)
            {
                continue;
            }

            var duplicate = existingMemories.Any(existing =>
                string.Equals(
                    existing.Content,
                    memory.Content,
                    StringComparison.OrdinalIgnoreCase));

            if (duplicate)
            {
                continue;
            }

            var conflictingSubject =
                existingMemories.Any(existing =>
                    string.Equals(
                        existing.Subject,
                        memory.Subject,
                        StringComparison.OrdinalIgnoreCase));

            // Do not automatically overwrite existing facts.
            if (conflictingSubject)
            {
                continue;
            }

            await _store.UpsertAsync(
                memory,
                cancellationToken);

            existingMemories.Add(memory);

            savedCount++;
        }

        return savedCount;
    }
}
