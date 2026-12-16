using Engram.Core.Abstractions;
using Engram.Core.Models;

namespace Engram.Application.Memory;

public sealed class MemoryCandidateLearningService(
    IGeneralMemoryExtractor extractor,
    GeneralMemoryExtractionPolicy policy,
    IMemoryCandidateStore candidateStore)
{
    public async Task<IReadOnlyList<StoredMemoryCandidate>>
        ProposeAsync(
            string userId,
            string model,
            string userMessage,
            CancellationToken cancellationToken = default)
    {
        if (!policy.CanProcess(userMessage))
            return [];

        var extracted = await extractor.ExtractAsync(
            model,
            userMessage,
            cancellationToken);

        var saved = new List<StoredMemoryCandidate>();

        foreach (var candidate in extracted.Take(5))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var validated = policy.Validate(
                userMessage,
                candidate);

            if (validated is null)
                continue;

            var stored = new StoredMemoryCandidate(
                Id: Guid.NewGuid(),
                UserId: userId,
                Subject: validated.Subject!,
                Content: validated.Content!,
                Type: validated.Type!,
                Tags: validated.Tags!.OfType<string>().ToArray(),
                Evidence: validated.Evidence!,
                Importance: validated.Importance!.Value,
                Status: "pending",
                CreatedAt: DateTimeOffset.UtcNow);

            var added = await candidateStore.AddAsync(
                stored,
                cancellationToken);

            if (added)
                saved.Add(stored);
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