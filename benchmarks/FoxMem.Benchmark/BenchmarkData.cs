using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FoxMem.Core.Models;

namespace FoxMem.Benchmark;

internal sealed record BenchmarkData(
    SeedMemory[] Memories,
    ExtractionCase[] Extraction,
    RetrievalCase[] Retrieval,
    DuplicateCase[] Duplicates)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static BenchmarkData Load(string path)
    {
        var data = JsonSerializer.Deserialize<BenchmarkData>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("The dataset is empty.");

        // A misspelt key would otherwise look like a model mistake.
        var keys = data.Memories.Select(memory => memory.Key).ToHashSet();
        var unknown = data.Retrieval.SelectMany(item => item.Relevant)
            .Concat(data.Duplicates.Select(item => item.Memory).OfType<string>())
            .Where(key => !keys.Contains(key))
            .ToArray();

        if (keys.Count != data.Memories.Length || unknown.Length > 0)
        {
            throw new InvalidDataException($"The dataset has repeated or unknown keys: {string.Join(", ", unknown)}");
        }

        return data;
    }
}

internal sealed record SeedMemory(string Key, string Subject, string Content, MemoryType Type, string[] Tags);

/// <param name="Facts">What FoxMem should suggest. Empty when the message holds nothing worth keeping.</param>
internal sealed record ExtractionCase(string Name, string Message, ExpectedFact[] Facts)
{
    /// <summary>Splits the result into facts that were missed and suggestions that match no expected fact.</summary>
    public (ExpectedFact[] Missed, string[] Unexpected) Compare(IReadOnlyCollection<string> suggestions)
    {
        var missed = Facts.Where(fact => !fact.Optional && !suggestions.Any(fact.Matches)).ToArray();
        var unexpected = suggestions.Where(text => !Facts.Any(fact => fact.Matches(text))).ToArray();
        return (missed, unexpected);
    }
}

/// <param name="Patterns">Regular expressions that must all match the suggested text, ignoring case.</param>
/// <param name="Optional">Allows a reasonable suggestion without requiring it.</param>
internal sealed record ExpectedFact(string[] Patterns, bool Optional = false)
{
    public bool Matches(string text)
    {
        return Patterns.All(pattern =>
            Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }
}

/// <param name="Relevant">Keys of the memories that help answer the question. Empty when none do.</param>
internal sealed record RetrievalCase(string Question, string[] Relevant);

/// <param name="Memory">Key of the stored memory that the candidate relates to, or null when it is new.</param>
internal sealed record DuplicateCase(string Subject, string Content, string? Memory, ReviewRecommendation Expected);
