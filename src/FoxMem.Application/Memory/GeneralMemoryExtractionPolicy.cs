using System.Text.RegularExpressions;

namespace FoxMem.Application.Memory;

public sealed class GeneralMemoryExtractionPolicy
{
    private static readonly Regex SubjectPattern = new(
        @"^[a-z0-9_]+(?:\.[a-z0-9_]+)+$",
        RegexOptions.CultureInvariant |
        RegexOptions.NonBacktracking);

    private static readonly Regex SecretPattern = new(
        @"\b(?:password|passphrase|api[\s_-]*key|" +
        @"access[\s_-]*token|private[\s_-]*key|" +
        @"recovery[\s_-]*phrase|seed[\s_-]*phrase)\b",
        RegexOptions.IgnoreCase |
        RegexOptions.CultureInvariant |
        RegexOptions.NonBacktracking);

    public bool CanProcess(string? message)
    {
        return !string.IsNullOrWhiteSpace(message) &&
               message.Length <= 4000 &&
               !SecretPattern.IsMatch(message);
    }

    public GeneralMemoryCandidate? Validate(string originalMessage, GeneralMemoryCandidate candidate)
    {
        if (!CanProcess(originalMessage))
        {
            return null;
        }

        var subject = candidate.Subject?
            .Trim()
            .ToLowerInvariant();

        var content = candidate.Content?.Trim();

        var type = candidate.Type?
            .Trim()
            .ToLowerInvariant();

        var evidence = candidate.Evidence;
        var tags = candidate.Tags;

        // Validate subject.
        if (string.IsNullOrWhiteSpace(subject) ||
            subject.Length > 128 ||
            !SubjectPattern.IsMatch(subject))
        {
            return null;
        }

        // Validate content.
        if (string.IsNullOrWhiteSpace(content) ||
            content.Length > 1000 ||
            content.Any(char.IsControl))
        {
            return null;
        }

        // Validate memory type.
        if (type is not (
            "semantic" or "episodic" or "procedural"))
        {
            return null;
        }

        // Validate supporting evidence.
        if (string.IsNullOrWhiteSpace(evidence) ||
            evidence.Length < 8 ||
            evidence.Length > 1000 ||
            !originalMessage.Contains(
                evidence,
                StringComparison.Ordinal))
        {
            return null;
        }

        // Validate importance.
        if (candidate.Importance is not double importance ||
            !double.IsFinite(importance) ||
            importance is < 0 or > 1)
        {
            return null;
        }

        // Validate tags.
        if (tags is null ||
            tags.Length == 0 ||
            tags.Length > 12)
        {
            return null;
        }

        if (tags.Any(tag =>
                string.IsNullOrWhiteSpace(tag) ||
                tag.Length > 64 ||
                tag.Any(char.IsControl)))
        {
            return null;
        }

        var normalisedTags = tags
            .OfType<string>()
            .Select(tag => tag.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // Reject obvious credential-related candidates.
        if (SecretPattern.IsMatch(subject) ||
            SecretPattern.IsMatch(content) ||
            SecretPattern.IsMatch(evidence) ||
            normalisedTags.Any(tag =>
                SecretPattern.IsMatch(tag)))
        {
            return null;
        }

        return new GeneralMemoryCandidate(
            subject,
            content,
            type,
            normalisedTags,
            evidence,
            importance);
    }
}
