using FoxMem.Core.Models;

namespace FoxMem.Api.Contracts;

/// <summary>
/// Subjects are ones already in use, including any the user has not applied yet. Model is only for an online model that
/// the user agreed to send this memory to. Anything else uses the local model.
/// </summary>
public sealed record SuggestCategoriesRequest(string[]? Subjects, string? Model = null)
{
    // Enough to keep related memories together without crowding out the memory in a small context.
    private const int MaxSubjects = 60;

    public string[] GetSubjects() => (Subjects ?? [])
        .Where(subject => !string.IsNullOrWhiteSpace(subject) && subject.Length <= 128)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(MaxSubjects)
        .ToArray();
}

public sealed record CategoryChangeRequest(
    Guid Id,
    DateTimeOffset UpdatedAt,
    MemoryType? Type,
    string? Subject,
    string[]? Tags);

public sealed record ApplyCategoriesRequest(Guid RunId, CategoryChangeRequest?[]? Changes)
{
    private const int MaxChanges = 500;

    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();

        if (RunId == Guid.Empty)
        {
            errors["runId"] = ["A run ID is required."];
        }

        if (Changes is not { Length: > 0 and <= MaxChanges } || Changes.Contains(null))
        {
            errors["changes"] = [$"Send between 1 and {MaxChanges} changes."];
            return errors;
        }

        foreach (var change in Changes)
        {
            foreach (var (name, messages) in
                MemoryRequest.ValidateCategories(change!.Type, change.Subject, change.Tags))
            {
                errors[name] = messages;
            }
        }

        return errors;
    }

    public MemoryCategoryChange[] ToChanges() => Changes!.Select(change => new MemoryCategoryChange(
        change!.Id,
        change.UpdatedAt,
        new MemoryCategories(
            change.Type!.Value,
            string.IsNullOrWhiteSpace(change.Subject) ? null : change.Subject.Trim(),
            MemoryRequest.CleanTags(change.Tags)))).ToArray();
}
