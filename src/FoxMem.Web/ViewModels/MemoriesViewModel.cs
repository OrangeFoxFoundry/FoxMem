using System.Net;
using System.Text.Json;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class MemoriesViewModel
{
    private readonly FoxMemApiClient _api;

    public MemoriesViewModel(FoxMemApiClient api)
    {
        _api = api;
    }

    public IReadOnlyList<MemoryDto> Memories { get; private set; } = [];
    public bool IsLoading { get; private set; }
    public string? Error { get; private set; }
    public string SearchText { get; set; } = "";
    public string SubjectFilter { get; set; } = "";
    public string TypeFilter { get; set; } = "";
    public string StatusFilter { get; set; } = "active";
    public string SortBy { get; set; } = "updated";
    public bool PinnedOnly { get; set; }
    public Guid? SelectedId { get; private set; }

    public MemoryDraft? Draft { get; private set; }
    public bool IsAdding => Draft is { IsNew: true };
    public bool ConfirmDelete { get; private set; }
    public bool IsSaving { get; private set; }
    public string? ActionError { get; private set; }
    public string? Notice { get; private set; }

    public MemoryDto? SelectedMemory => Memories.FirstOrDefault(m => m.Id == SelectedId);

    public int ActiveCount => Memories.Count(m => !IsExpired(m));
    public int ExpiredCount => Memories.Count - ActiveCount;
    public int PinnedCount => Memories.Count(m => m.IsPinned && !IsExpired(m));

    public string[] Subjects => Memories
        .Select(m => m.Subject)
        .OfType<string>()
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public string[] Types => Memories.Select(m => m.Type)
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public IReadOnlyList<MemoryDto> VisibleMemories
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            IEnumerable<MemoryDto> query = Memories;
            query = StatusFilter switch
            {
                "active" => query.Where(m => !IsExpired(m, now)),
                "expired" => query.Where(m => IsExpired(m, now)),
                _ => query
            };

            if (PinnedOnly)
            {
                query = query.Where(m => m.IsPinned);
            }

            if (!string.IsNullOrEmpty(SubjectFilter))
            {
                query = query.Where(m => string.Equals(m.Subject, SubjectFilter, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(TypeFilter))
            {
                query = query.Where(m => string.Equals(m.Type, TypeFilter, StringComparison.OrdinalIgnoreCase));
            }

            var text = SearchText.Trim();
            if (text.Length > 0)
            {
                query = query.Where(m => Contains(m.Content, text) || Contains(m.Subject, text) ||
                    (m.Tags?.Any(tag => Contains(tag, text)) ?? false));
            }

            IOrderedEnumerable<MemoryDto> sorted = SortBy switch
            {
                "oldest" => query.OrderBy(m => m.UpdatedAt),
                "importance" => query.OrderByDescending(m => m.Importance),
                "confidence" => query.OrderByDescending(m => m.Confidence),
                "subject" => query.OrderBy(m => m.Subject, StringComparer.OrdinalIgnoreCase),
                _ => query.OrderByDescending(m => m.UpdatedAt)
            };

            return sorted.ThenBy(m => m.Id).ToArray();
        }
    }

    public void Select(Guid id)
    {
        // Keep unsaved changes until they are saved or cancelled.
        if (IsSaving || Draft is not null)
        {
            return;
        }

        SelectedId = id;
        ClearAction();
    }

    public void CloseDetails()
    {
        if (IsSaving)
        {
            return;
        }

        SelectedId = null;
        ClearAction();
    }

    public void BeginAdd()
    {
        // Keep unsaved changes until they are saved or cancelled.
        if (IsSaving || Draft is not null)
        {
            return;
        }

        SelectedId = null;
        ClearAction();
        Draft = new MemoryDraft();
    }

    public void BeginEdit()
    {
        if (IsSaving || SelectedMemory is not { } memory)
        {
            return;
        }

        ClearAction();
        Draft = new MemoryDraft(memory);
    }

    public void BeginDelete()
    {
        if (IsSaving || SelectedMemory is null)
        {
            return;
        }

        ClearAction();
        ConfirmDelete = true;
    }

    public void CancelAction()
    {
        if (!IsSaving)
        {
            ClearAction();
        }
    }

    public Task SaveAsync() => RunActionAsync(async () =>
    {
        if (Draft is not { } draft)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(draft.Content))
        {
            ActionError = "Enter the text of the memory.";
            return;
        }

        if (draft.IsNew)
        {
            await AddAsync(draft);
            return;
        }

        if (SelectedMemory is not { } memory)
        {
            return;
        }

        var updated = await _api.UpdateMemoryAsync(draft.ApplyTo(memory));
        Memories = Memories.Select(m => m.Id == updated.Id ? updated : m).ToArray();
        ClearMissingFilters();
        ClearAction();
        Notice = "Memory saved.";
    });

    private async Task AddAsync(MemoryDraft draft)
    {
        var memory = draft.ApplyTo(new MemoryDto(Guid.Empty, null, "", "", DateTimeOffset.UtcNow, null));
        if (Memories.Any(m => m.Content == memory.Content && !IsExpired(m)))
        {
            ActionError = "This memory is already saved.";
            return;
        }

        var added = await _api.CreateMemoryAsync(memory);
        Memories = [added, .. Memories];
        ClearAction();
        SelectedId = added.Id;
        Notice = "Memory added.";
    }

    public Task DeleteAsync() => RunActionAsync(async () =>
    {
        if (SelectedMemory is not { } memory || !ConfirmDelete)
        {
            return;
        }

        await _api.DeleteMemoryAsync(memory.Id);
        Memories = Memories.Where(m => m.Id != memory.Id).ToArray();
        SelectedId = null;
        ClearMissingFilters();
        ClearAction();
        Notice = "Memory deleted.";
    });

    private async Task RunActionAsync(Func<Task> action)
    {
        if (IsSaving || IsLoading)
        {
            return;
        }

        IsSaving = true;
        ActionError = null;

        try
        {
            await action();
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.BadRequest)
        {
            ActionError = "The API rejected the changes. Use up to 32 tags of 100 characters each, " +
                "and check the length of the text and subject.";
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            ActionError = "This memory no longer exists. Copy any text you need, then cancel and refresh.";
        }
        catch (OperationCanceledException)
        {
            ActionError = "The API request timed out. Refresh to check whether the change was made.";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ActionError = Describe(exception);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ClearAction()
    {
        Draft = null;
        ConfirmDelete = false;
        ActionError = null;
        Notice = null;
    }

    public void ClearFilters()
    {
        SearchText = "";
        SubjectFilter = "";
        TypeFilter = "";
        StatusFilter = "active";
        SortBy = "updated";
        PinnedOnly = false;
    }

    public static bool IsExpired(MemoryDto memory) => IsExpired(memory, DateTimeOffset.UtcNow);

    private static bool IsExpired(MemoryDto memory, DateTimeOffset now) =>
        memory.ExpiresAt is { } expires && expires <= now;

    private static bool Contains(string? value, string text) =>
        value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading || IsSaving)
        {
            return;
        }

        IsLoading = true;
        Error = null;
        ActionError = null;
        Notice = null;

        try
        {
            Memories = await _api.GetMemoriesAsync(cancellationToken);

            if (SelectedMemory is null && !IsAdding)
            {
                SelectedId = null;
                ClearAction();
            }

            ClearMissingFilters();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Error = Describe(exception);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ClearMissingFilters()
    {
        if (!string.IsNullOrEmpty(SubjectFilter) &&
            !Subjects.Contains(SubjectFilter, StringComparer.OrdinalIgnoreCase))
        {
            SubjectFilter = "";
        }

        if (!string.IsNullOrEmpty(TypeFilter) && !Types.Contains(TypeFilter, StringComparer.OrdinalIgnoreCase))
        {
            TypeFilter = "";
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException;

    private static string Describe(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "The API key is missing or invalid.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "The API denied access.",
        HttpRequestException { StatusCode: { } status } => $"API returned HTTP {(int)status}.",
        HttpRequestException => "The FoxMem API could not be reached.",
        OperationCanceledException => "The API request timed out.",
        JsonException => "The API returned an unexpected response format.",
        _ => "The API returned an empty or invalid response."
    };
}

/// <summary>The fields that can be edited on the Memories page.</summary>
public sealed class MemoryDraft
{
    /// <summary>Starts a new memory.</summary>
    public MemoryDraft()
    {
        IsNew = true;
        Content = "";
        Subject = "";
        Type = "semantic";
        Tags = "";
    }

    public MemoryDraft(MemoryDto memory)
    {
        Content = memory.Content;
        Subject = memory.Subject ?? "";
        Type = memory.Type;
        // One tag per line, as a tag can contain a comma.
        Tags = string.Join('\n', memory.Tags ?? []);
        IsPinned = memory.IsPinned;
    }

    public bool IsNew { get; }
    public string Content { get; set; }
    public string Subject { get; set; }
    public string Type { get; set; }
    public string Tags { get; set; }
    public bool IsPinned { get; set; }

    public MemoryDto ApplyTo(MemoryDto memory) => memory with
    {
        Content = Content.Trim(),
        Subject = string.IsNullOrWhiteSpace(Subject) ? null : Subject.Trim(),
        Type = Type,
        Tags = Tags.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        IsPinned = IsPinned
    };
}
