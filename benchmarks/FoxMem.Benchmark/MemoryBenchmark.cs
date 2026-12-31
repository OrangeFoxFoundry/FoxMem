using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.ModelManagement;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Benchmark;

/// <summary>Runs each part of FoxMem's memory pipeline against the dataset and scores it.</summary>
internal sealed class MemoryBenchmark
{
    private const string UserId = "benchmark";

    // These match MemoryContextBuilder and the default reranking candidate limit.
    private const int ContextLimit = 5;
    private const int SearchLimit = 10;

    private readonly IServiceProvider _services;
    private readonly BenchmarkData _data;
    private readonly WarningCounter _warnings;

    public MemoryBenchmark(IServiceProvider services, BenchmarkData data, WarningCounter warnings)
    {
        _services = services;
        _data = data;
        _warnings = warnings;
    }

    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="categorised">Whether to keep the subjects and tags from the dataset.</param>
    public async Task StoreMemoriesAsync(CancellationToken cancellationToken, bool categorised = true)
    {
        var store = _services.GetRequiredService<IMemoryStore>();
        var savedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        foreach (var memory in _data.Memories)
        {
            await store.UpsertAsync(new Memory
            {
                Id = CreateId(memory.Key),
                UserId = UserId,
                Subject = categorised ? memory.Subject : null,
                Content = memory.Content,
                Type = categorised ? memory.Type : MemoryType.Semantic,
                Tags = categorised ? memory.Tags : [],
                CreatedAt = savedAt,
                UpdatedAt = savedAt
            }, cancellationToken);
        }

        await IndexAsync(_data.Memories.Length, cancellationToken);
    }

    private async Task IndexAsync(int expected, CancellationToken cancellationToken)
    {
        var result = await _services.GetRequiredService<MemoryEmbeddingIndexer>().IndexAsync(UserId, cancellationToken);

        if (result.Indexed != expected)
        {
            throw new InvalidDataException($"Only {result.Indexed} of {expected} memories were indexed.");
        }
    }

    public async Task<SectionResult> RunExtractionAsync(CancellationToken cancellationToken)
    {
        var extractor = _services.GetRequiredService<IGeneralMemoryExtractor>();
        var policy = _services.GetRequiredService<GeneralMemoryExtractionPolicy>();
        var found = new Tally("Expected facts suggested");
        var correct = new Tally("Suggestions that were expected");
        var quiet = new Tally("Messages rightly left alone");
        var allowed = new Tally("Suggestions accepted by the policy");

        return await RunAsync("Extraction", _data.Extraction, item => item.Name, async (item, token) =>
        {
            var required = item.Facts.Count(fact => !fact.Optional);
            found.Total += required;
            quiet.Total += item.Facts.Length == 0 ? 1 : 0;

            var candidates = policy.CanProcess(item.Message)
                ? await extractor.ExtractAsync(ModelLibrary.LauncherId, item.Message, token)
                : [];
            var accepted = candidates
                .Select(candidate => policy.Validate(item.Message, candidate)?.Content)
                .OfType<string>()
                .ToArray();
            var (missed, unexpected) = item.Compare(accepted);

            found.Passed += required - missed.Length;
            correct.Add(accepted.Length - unexpected.Length, accepted.Length);
            quiet.Passed += item.Facts.Length == 0 && accepted.Length == 0 ? 1 : 0;
            allowed.Add(accepted.Length, candidates.Count);

            return new CaseResult(item.Name, accepted,
            [
                .. missed.Select(fact => $"Missed: {string.Join(" + ", fact.Patterns)}"),
                .. unexpected.Select(text => $"Unexpected: {text}"),
                .. candidates
                    .Where(candidate => policy.Validate(item.Message, candidate) is null)
                    .Select(candidate => $"Rejected by the policy: {candidate.Content}")
            ]);
        }, TimeSpan.FromMinutes(2), [found, correct, quiet, allowed], cancellationToken);
    }

    public async Task<SectionResult> RunRetrievalAsync(string name, CancellationToken cancellationToken)
    {
        var search = _services.GetRequiredService<HybridMemoryRetriever>();
        var retriever = _services.GetRequiredService<IMemoryRetriever>();
        // Online chats use this when no local model is loaded.
        var strict = _services.GetRequiredService<StrictMemoryRetriever>();
        var keys = _data.Memories.ToDictionary(memory => CreateId(memory.Key), memory => memory.Key);
        var searched = new Tally("Relevant memories found by search");
        var kept = new Tally("Relevant memories given to the chat model");
        var correct = new Tally("Memories given that were relevant");
        var quiet = new Tally("Questions rightly given no memories");
        var strictKept = new Tally("No local model: relevant memories given");
        var strictCorrect = new Tally("No local model: given and relevant");
        var strictQuiet = new Tally("No local model: rightly given none");

        return await RunAsync(name, _data.Retrieval, item => item.Question, async (item, token) =>
        {
            searched.Total += item.Relevant.Length;
            kept.Total += item.Relevant.Length;
            quiet.Total += item.Relevant.Length == 0 ? 1 : 0;

            var candidates = await GetKeysAsync(search, item.Question, SearchLimit, token);
            searched.Passed += item.Relevant.Intersect(candidates).Count();

            var warnings = _warnings.Count;
            var given = await GetKeysAsync(retriever, item.Question, ContextLimit, token);

            if (_warnings.Count > warnings)
            {
                throw new InvalidDataException("Reranking or semantic search failed.");
            }

            kept.Passed += item.Relevant.Intersect(given).Count();
            correct.Add(given.Intersect(item.Relevant).Count(), given.Length);
            quiet.Passed += item.Relevant.Length == 0 && given.Length == 0 ? 1 : 0;

            var close = await GetKeysAsync(strict, item.Question, ContextLimit, token);
            var closeAndRelevant = close.Intersect(item.Relevant).Count();
            strictKept.Add(closeAndRelevant, item.Relevant.Length);
            strictCorrect.Add(closeAndRelevant, close.Length);
            strictQuiet.Add(item.Relevant.Length == 0 && close.Length == 0 ? 1 : 0, item.Relevant.Length == 0 ? 1 : 0);

            return new CaseResult(item.Question, given,
            [
                .. item.Relevant.Except(candidates).Select(key => $"Not found by search: {key}"),
                .. item.Relevant.Intersect(candidates).Except(given).Select(key => $"Dropped by reranking: {key}"),
                .. given.Except(item.Relevant).Select(key => $"Not relevant: {key}")
            ]);
        }, Timeout.InfiniteTimeSpan, [searched, kept, correct, quiet, strictKept, strictCorrect, strictQuiet],
            cancellationToken);

        async Task<string[]> GetKeysAsync(IMemoryRetriever source, string question, int limit, CancellationToken token)
        {
            var results = await source.SearchAsync(UserId, question, limit, token);
            return results.Select(result => keys[result.Memory.Id]).ToArray();
        }
    }

    /// <summary>
    /// Removes every subject and tag, lets the model file the memories again and compares search before and after.
    /// The memories stay as the model filed them, so this has to be the last part.
    /// </summary>
    public async Task<SectionResult[]> RunOrganiseAsync(CancellationToken cancellationToken)
    {
        await StoreMemoriesAsync(cancellationToken, categorised: false);
        var before = await RunRetrievalAsync("Retrieval with no categories", cancellationToken);

        var categoriser = _services.GetRequiredService<IMemoryCategoriser>();
        var usable = new Tally("Usable suggestions");
        var distinct = new Tally("Suggestions with a subject of their own");
        var types = new Tally("Types that match the dataset");
        var changes = new List<MemoryCategoryChange>();
        var memories = (await _services.GetRequiredService<IMemoryStore>().GetAllAsync(UserId, cancellationToken))
            .ToDictionary(memory => memory.Id);

        var organised = await RunAsync("Organise", _data.Memories, item => item.Content, async (item, token) =>
        {
            usable.Total++;
            // The page also passes the newest suggestions first.
            var subjects = changes.Select(change => change.Categories.Subject!).Reverse().ToArray();
            var suggestion = await categoriser.SuggestAsync(item.Content, subjects, token);
            var isNew = !subjects.Contains(suggestion.Subject);
            usable.Passed++;
            distinct.Add(isNew ? 1 : 0, 1);
            types.Add(suggestion.Type == item.Type ? 1 : 0, 1);
            changes.Add(new MemoryCategoryChange(CreateId(item.Key), memories[CreateId(item.Key)].UpdatedAt, suggestion));

            return new CaseResult(item.Content,
                [$"{suggestion.Subject} ({suggestion.Type}): {string.Join(", ", suggestion.Tags)}"],
                [
                    .. isNew ? Array.Empty<string>() : [$"Subject used twice: {suggestion.Subject}"],
                    .. suggestion.Type == item.Type ? Array.Empty<string>() : [$"Called {suggestion.Type}, not {item.Type}"]
                ]);
        }, TimeSpan.FromSeconds(60), [usable, distinct, types], cancellationToken);

        var changed = await _services.GetRequiredService<IMemoryCategoryStore>()
            .ApplyAsync(UserId, Guid.NewGuid(), changes, cancellationToken);
        await IndexAsync(changed.Count, cancellationToken);
        var after = await RunRetrievalAsync("Retrieval after organising", cancellationToken);
        return [before, organised, after];
    }

    public async Task<SectionResult> RunDuplicatesAsync(CancellationToken cancellationToken)
    {
        var service = _services.GetRequiredService<MemoryResolutionService>();
        var compared = new Tally("Related memories compared");
        var related = new Tally("Relationships to them that were right");
        var fresh = new Tally("New facts not called duplicate or conflict");
        var advice = new Tally("Overall advice that was right");

        return await RunAsync("Duplicates", _data.Duplicates, item => item.Content, async (item, token) =>
        {
            compared.Total += item.Memory is null ? 0 : 1;
            related.Total += item.Memory is null ? 0 : 1;
            fresh.Total += item.Memory is null ? 1 : 0;
            advice.Total++;

            var candidate = new StoredMemoryCandidate(CreateId(item.Content), UserId, item.Subject, item.Content,
                "semantic", ["benchmark"], item.Content, 0.5, CandidateStatus.Pending, DateTimeOffset.UtcNow);
            var report = await service.ResolveAsync(candidate, token);
            var problems = new List<string>();

            if (item.Memory is null)
            {
                var wrong = report.Comparisons
                    .Where(item => item.Relationship is MemoryRelationship.Duplicate or MemoryRelationship.Conflict)
                    .Select(item => $"Called {item.Relationship}: {item.Content}")
                    .ToArray();
                fresh.Passed += wrong.Length == 0 ? 1 : 0;
                problems.AddRange(wrong);
            }
            else if (report.Comparisons.FirstOrDefault(c => c.MemoryId == CreateId(item.Memory)) is { } comparison)
            {
                // The names match, for example Duplicate in both enums.
                var right = comparison.Relationship.ToString() == item.Expected.ToString();
                compared.Passed++;
                related.Passed += right ? 1 : 0;
                if (!right)
                {
                    problems.Add($"Called {comparison.Relationship}, not {item.Expected}: {comparison.Content}");
                }
            }
            else
            {
                problems.Add($"Not compared: {item.Memory}");
            }

            advice.Passed += report.Recommendation == item.Expected ? 1 : 0;
            if (report.Recommendation != item.Expected)
            {
                var limit = report.ComparisonLimitReached ? " because more memories were related than it can compare" : "";
                problems.Add($"Advice was {report.Recommendation}, not {item.Expected}{limit}");
            }

            return new CaseResult(item.Content,
                [.. report.Comparisons.Select(c => $"{c.Relationship}: {c.Content}")], [.. problems]);
        }, TimeSpan.FromSeconds(30), [compared, related, fresh, advice], cancellationToken);
    }

    /// <summary>Runs every case with the same time limit as the API. A failure loses marks and does not stop the run.</summary>
    private static async Task<SectionResult> RunAsync<T>(
        string name,
        T[] cases,
        Func<T, string> getName,
        Func<T, CancellationToken, Task<CaseResult>> run,
        TimeSpan limit,
        Tally[] tallies,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var results = new List<CaseResult>();
        var completed = new Tally("Cases that finished without an error");

        foreach (var item in cases)
        {
            completed.Total++;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(limit);

            try
            {
                results.Add(await run(item, timeout.Token));
                completed.Passed++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                var reason = timeout.IsCancellationRequested ? "Timed out" : exception.Message;
                results.Add(new CaseResult(getName(item), [], [$"Failed: {reason}"]));
            }

            Console.Write($"\r{name}: {results.Count} of {cases.Length}");
        }

        Console.WriteLine();
        return new SectionResult(name, Math.Round(timer.Elapsed.TotalSeconds, 1),
            [.. tallies.Append(completed).Select(tally => new Metric(tally.Name, tally.Passed, tally.Total))], results);
    }

    /// <summary>The reranker sees memory IDs, so random ones would change its prompt on every run.</summary>
    private static Guid CreateId(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    private sealed class Tally(string name)
    {
        public string Name { get; } = name;
        public int Passed { get; set; }
        public int Total { get; set; }

        public void Add(int passed, int total)
        {
            Passed += passed;
            Total += total;
        }
    }
}
