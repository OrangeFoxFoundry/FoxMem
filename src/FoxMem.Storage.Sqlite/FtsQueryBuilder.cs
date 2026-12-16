using System.Text.RegularExpressions;

namespace FoxMem.Storage.Sqlite;

internal static partial class FtsQueryBuilder
{
    private static readonly HashSet<string> StopWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "is", "am", "are",
            "was", "were", "what", "which", "who",
            "where", "when", "how", "why", "do",
            "does", "did", "i", "me", "my", "you",
            "your", "it", "of", "to", "for",
            "in", "on", "and", "or", "with"
        };

    public static string Build(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var terms = TokenPattern()
            .Matches(query)
            .Select(match => match.Value)
            .Where(term => !StopWords.Contains(term))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(32)
            .Select(term => $"\"{term}\"");

        return string.Join(" OR ", terms);
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}\p{M}]*")]
    private static partial Regex TokenPattern();
}
