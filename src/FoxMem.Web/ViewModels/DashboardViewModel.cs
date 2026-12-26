using System.Net;
using System.Text.Json;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class DashboardViewModel
{
    private readonly FoxMemApiClient _api;
    private readonly ChatApiClient _chat;

    public DashboardViewModel(FoxMemApiClient api, ChatApiClient chat)
    {
        _api = api;
        _chat = chat;
    }

    public bool IsLoading { get; private set; }

    public string? Error { get; private set; }

    public bool NeedsChatModel { get; private set; }

    public DateTimeOffset? RetrievedAt { get; private set; }

    public IReadOnlyList<MemoryDto> ActiveMemories { get; private set; } = [];

    public IReadOnlyList<MemoryCandidateDto> PendingCandidates { get; private set; } = [];

    public int ActiveMemoryCount => ActiveMemories.Count;

    public int PendingCandidateCount => PendingCandidates.Count;

    public int SubjectCount => ActiveMemories
        .Where(memory => !string.IsNullOrWhiteSpace(memory.Subject))
        .Select(memory => memory.Subject)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Count();

    public IEnumerable<MemoryDto> RecentMemories =>
        ActiveMemories
            .OrderByDescending(memory => memory.UpdatedAt)
            .Take(6);

    public bool IsConnected => RetrievedAt.HasValue && Error is null;

    public bool HasMemories => ActiveMemoryCount > 0;

    public bool HasPendingCandidates => PendingCandidateCount > 0;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        Error = null;
        RetrievedAt = null;

        ActiveMemories = [];
        PendingCandidates = [];

        try
        {
            var snapshot = await _api.GetDashboardAsync(cancellationToken);

            ActiveMemories = snapshot.Memories
                .Where(memory => memory.ExpiresAt is null || memory.ExpiresAt > snapshot.RetrievedAt)
                .ToArray();

            PendingCandidates = snapshot.PendingCandidates
                .OrderByDescending(candidate => candidate.CreatedAt)
                .ToArray();

            RetrievedAt = snapshot.RetrievedAt;
        }
        catch (HttpRequestException exception)
        {
            Error = exception.StatusCode switch
            {
                HttpStatusCode.Unauthorized =>
                    "The API key is missing or invalid.",

                HttpStatusCode.Forbidden =>
                    "The API denied access.",

                _ when exception.StatusCode is not null =>
                    $"API returned HTTP {(int)exception.StatusCode.Value}.",

                _ => "The FoxMem API could not be reached."
            };
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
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

    /// <summary>Asks for models the way chat does, so this also covers a separate model server.</summary>
    public async Task CheckChatAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            NeedsChatModel = (await _chat.GetModelsAsync(timeout.Token)).Length == 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
            or JsonException or InvalidDataException)
        {
            NeedsChatModel = true;
        }
    }
}
