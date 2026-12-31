using FoxMem.Core.Models;

namespace FoxMem.Api.Contracts;

public sealed record MemoryRequest(
    string? Content,
    MemoryType? Type,
    string? Subject = null,
    string[]? Tags = null,
    double Importance = 0.5,
    double Confidence = 1.0,
    bool IsPinned = false,
    DateTimeOffset? ExpiresAt = null,
    string? SourceConversationId = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(Content))
        {
            errors["content"] = ["Content is required."];
        }
        else if (Content.Length > 16000)
        {
            errors["content"] = ["Content is too long."];
        }

        foreach (var (name, messages) in ValidateCategories(Type, Subject, Tags))
        {
            errors[name] = messages;
        }

        if (!double.IsFinite(Importance) || Importance is < 0 or > 1)
        {
            errors["importance"] = ["Importance must be between 0 and 1."];
        }

        if (!double.IsFinite(Confidence) || Confidence is < 0 or > 1)
        {
            errors["confidence"] = ["Confidence must be between 0 and 1."];
        }

        if (SourceConversationId?.Length > 256)
        {
            errors["sourceConversationId"] = ["Source conversation ID is too long."];
        }

        return errors;
    }

    internal static Dictionary<string, string[]> ValidateCategories(MemoryType? type, string? subject, string[]? tags)
    {
        var errors = new Dictionary<string, string[]>();

        if (type is null || !Enum.IsDefined(type.Value))
        {
            errors["type"] = ["Invalid memory type."];
        }

        if (subject?.Length > 256)
        {
            errors["subject"] = ["Subject is too long."];
        }

        if (tags is not null &&
            (tags.Length > 32 || tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Length > 100)))
        {
            errors["tags"] = ["Invalid memory tags."];
        }

        return errors;
    }

    internal static string[] CleanTags(string[]? tags) => tags?
        .Select(tag => tag.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray() ?? [];

    public Memory ToMemory(string userId, Memory? existing = null)
    {
        var now = DateTimeOffset.UtcNow;

        return new Memory
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            UserId = userId,
            Content = Content!.Trim(),
            Type = Type!.Value,
            Subject = Subject?.Trim(),

            Tags = CleanTags(Tags),

            Importance = Importance,
            Confidence = Confidence,
            IsPinned = IsPinned,
            SourceConversationId = SourceConversationId,
            ExpiresAt = ExpiresAt,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now
        };
    }
}
