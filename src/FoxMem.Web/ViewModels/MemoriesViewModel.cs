using System.Net;
using System.Text.Json;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class MemoriesViewModel
{
    private readonly IFoxMemApiClient _api;

    public MemoriesViewModel(IFoxMemApiClient api)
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
                query = query.Where(m => string.Equals(m.Subject, SubjectFilter,
                    StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(TypeFilter))
            {
                query = query.Where(m => string.Equals(m.Type, TypeFilter,
                    StringComparison.OrdinalIgnoreCase));
            }

            var text = SearchText.Trim();
            if (text.Length > 0)
            {
                query = query.Where(m => Contains(m.Content, text) ||
                    Contains(m.Subject, text) ||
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

    public void Select(Guid id) => SelectedId = id;
    public void CloseDetails() => SelectedId = null;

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
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        Error = null;

        try
        {
            Memories = await _api.GetMemoriesAsync(cancellationToken);

            if (SelectedMemory is null)
            {
                SelectedId = null;
            }

            if (!string.IsNullOrEmpty(SubjectFilter) &&
                !Subjects.Contains(SubjectFilter, StringComparer.OrdinalIgnoreCase))
            {
                SubjectFilter = "";
            }

            if (!string.IsNullOrEmpty(TypeFilter) &&
                !Types.Contains(TypeFilter, StringComparer.OrdinalIgnoreCase))
            {
                TypeFilter = "";
            }
        }
        catch (HttpRequestException exception)
        {
            Error = exception.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "The API key is missing or invalid.",
                HttpStatusCode.Forbidden => "The API denied access.",
                _ when exception.StatusCode is not null =>
                    $"API returned HTTP {(int)exception.StatusCode.Value}.",
                _ => "The FoxMem API could not be reached."
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Error = "The API request timed out.";
        }
        catch (JsonException)
        {
            Error = "The API returned an unexpected response format.";
        }
        catch (InvalidDataException)
        {
            Error = "The API returned an empty or invalid response.";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
