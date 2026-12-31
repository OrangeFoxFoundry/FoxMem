using System.Text.RegularExpressions;
using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

/// <summary>Checks the subject, type and tags that a model suggests for a memory.</summary>
public static partial class MemoryCategoryPolicy
{
    private const int MaxTags = 8;

    /// <summary>Returns null if the suggestion can't be used. Small slips, such as capitals, are put right.</summary>
    public static MemoryCategories? Create(string? subject, string? type, IEnumerable<string?>? tags)
    {
        // Models often write "3d-printer" or "3D printer" in place of "3d_printer".
        subject = Separators().Replace(subject?.Trim().ToLowerInvariant() ?? "", "_");
        var words = Clean(tags);

        return GeneralMemoryExtractionPolicy.IsSubject(subject) && ParseType(type) is { } known && words.Length > 0 &&
            !GeneralMemoryExtractionPolicy.MentionsSecret(subject) &&
            !words.Any(GeneralMemoryExtractionPolicy.MentionsSecret)
                ? new MemoryCategories(known, subject, words)
                : null;
    }

    private static string[] Clean(IEnumerable<string?>? tags) => (tags ?? [])
        .OfType<string>()
        .Select(tag => tag.Trim().ToLowerInvariant())
        .Where(tag => tag.Length is > 0 and <= 64 && !tag.Any(char.IsControl))
        .Distinct(StringComparer.Ordinal)
        .Take(MaxTags)
        .ToArray();

    private static MemoryType? ParseType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "semantic" => MemoryType.Semantic,
        "episodic" => MemoryType.Episodic,
        "procedural" => MemoryType.Procedural,
        _ => null
    };

    [GeneratedRegex(@"[\s-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}
