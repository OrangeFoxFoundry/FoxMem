using FoxMem.Core.Models;
using FoxMem.Web.Contracts;

namespace FoxMem.Web.ViewModels;

public enum ConflictCheck
{
    NotAvailable,
    /// <summary>An online chat only uses a local model that is already loaded, and none was.</summary>
    NoLocalModel,
    Running,
    Done,
    Incomplete,
    Failed
}

/// <summary>Relationship is only set once the chat model has compared the memory.</summary>
public sealed record SimilarMemory(Guid Id, string Content, MemoryRelationship? Relationship = null);

/// <summary>A memory that the user asked for in chat. Nothing is saved until they select Save.</summary>
public sealed class MemoryProposal
{
    // Longer memories may not fit in the context that is added to a reply.
    public const int MaxLength = 1000;

    private readonly CancellationTokenSource _comparison = new();
    private IReadOnlyList<SimilarMemory> _similar = [];

    public MemoryProposal(string text, string? editedMessage)
    {
        Text = text;
        EditedMessage = editedMessage;
        // Without any text to offer, let the user write it.
        EditText = text.Length == 0 ? "" : null;
    }

    public string Text { get; private set; }

    /// <summary>The new text for the last message, when the request came from editing it.</summary>
    public string? EditedMessage { get; }

    /// <summary>The text being changed, or null when it is not being edited.</summary>
    public string? EditText { get; set; }

    public MemoryDto? SameText { get; private set; }

    /// <summary>
    /// Search can return poor matches, so this stays empty while the chat model is checking them. If it cannot check,
    /// this holds the search results as they are.
    /// </summary>
    public IReadOnlyList<SimilarMemory> Similar => Check == ConflictCheck.Running ? [] : _similar;

    public bool MentionsSecret { get; private set; }
    public ConflictCheck Check { get; private set; }
    public string? Error { get; set; }

    /// <summary>Completes when the conflict check ends. The user does not have to wait for it.</summary>
    public Task Comparison { get; set; } = Task.CompletedTask;
    public CancellationToken Cancelled => _comparison.Token;

    public bool IsTooLong => Text.Length > MaxLength;
    public bool CanSave => EditText is null && SameText is null && Text.Length > 0 && !IsTooLong;
    public bool CanApplyEdit => EditText?.Trim() is { Length: > 0 and <= MaxLength };

    /// <summary>Replaces the proposal, as anything found for the old text no longer applies.</summary>
    public MemoryProposal ApplyEdit()
    {
        Cancel();
        return new MemoryProposal(EditText!.Trim(), EditedMessage);
    }

    public void Apply(SimilarMemoriesDto found)
    {
        SameText = found.SameText;
        MentionsSecret = found.MentionsSecret;
        _similar = found.Similar.Select(m => new SimilarMemory(m.Id, m.Content)).ToArray();
    }

    public void BeginCheck() => Check = ConflictCheck.Running;

    public void FailCheck() => Check = ConflictCheck.Failed;

    public void SkipCheck() => Check = ConflictCheck.NoLocalModel;

    public void Apply(MemoryComparisonReport? report)
    {
        if (report is null)
        {
            Check = ConflictCheck.NotAvailable;
            return;
        }

        Check = report.ComparisonLimitReached ? ConflictCheck.Incomplete : ConflictCheck.Done;
        var compared = report.Comparisons
            .Select(c => new SimilarMemory(c.MemoryId, c.Content, c.Relationship))
            .ToDictionary(m => m.Id);

        // Show every conflict, including those that the first search did not list.
        _similar = compared.Values
            .Where(m => m.Relationship is MemoryRelationship.Conflict or MemoryRelationship.Duplicate)
            .OrderBy(m => m.Relationship == MemoryRelationship.Conflict ? 0 : 1)
            .Concat(_similar
                .Where(m => compared.ContainsKey(m.Id))
                .Select(m => compared[m.Id])
                .Where(m => m.Relationship != MemoryRelationship.Unrelated))
            .DistinctBy(m => m.Id)
            .ToArray();
    }

    /// <summary>Stops the conflict check, so that it does not slow the reply.</summary>
    public void Cancel() => _comparison.Cancel();
}
