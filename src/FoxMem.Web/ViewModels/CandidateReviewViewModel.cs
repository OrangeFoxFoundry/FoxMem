using System.Net;
using System.Text.Json;
using FoxMem.Core.Models;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class CandidateReviewViewModel
{
    private readonly CandidateReviewApiClient _api;

    public CandidateReviewViewModel(CandidateReviewApiClient api)
    {
        _api = api;
    }

    public CandidateReviewItem[] Candidates { get; private set; } = [];
    public CandidateStatus? StatusFilter { get; private set; } = CandidateStatus.Pending;
    public string Search { get; set; } = "";
    public Guid? SelectedId { get; private set; }
    public CandidateReviewItem? Selected => Candidates.FirstOrDefault(c => c.Id == SelectedId);
    public CandidateResolutionReport? Resolution { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsResolving { get; private set; }
    public string? Error { get; private set; }
    public string? ResolutionError { get; private set; }
    public string? Notice { get; private set; }
    public bool? ConfirmApproval { get; private set; }

    public IEnumerable<CandidateReviewItem> VisibleCandidates =>
        Candidates.Where(c =>
        {
            var query = Search.Trim();
            return query.Length == 0 ||
                c.Content.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                c.Subject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                c.Evidence.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (c.Tags?.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)) ?? false);
        });

    public Task RefreshAsync() => RunAsync(() => RefreshCoreAsync());

    public Task SetFilterAsync(CandidateStatus? status) => RunAsync(async () =>
    {
        var items = await _api.ListAsync(status);
        StatusFilter = status;
        Candidates = items;
        SelectedId = null;
        Resolution = null;
        ResolutionError = null;
        ConfirmApproval = null;
    });

    private async Task RefreshCoreAsync()
    {
        Candidates = await _api.ListAsync(StatusFilter);
        ConfirmApproval = null;
        if (Selected is null)
        {
            SelectedId = null;
            Resolution = null;
            ResolutionError = null;
        }
        else
        {
            await LoadResolutionAsync(Selected.Id);
        }
    }

    public Task SelectAsync(Guid id) => RunAsync(async () =>
    {
        if (!Candidates.Any(c => c.Id == id))
        {
            return;
        }

        SelectedId = id;
        ConfirmApproval = null;
        await LoadResolutionAsync(id);
    });

    private async Task LoadResolutionAsync(Guid id)
    {
        Resolution = null;
        ResolutionError = null;
        try
        { Resolution = await _api.GetResolutionAsync(id); }
        catch (Exception ex) when (IsExpected(ex))
        {
            ResolutionError = "Couldn't load the saved comparison report. You can refresh or run another check.";
        }
    }

    public Task ResolveAsync() => RunAsync(async () =>
    {
        if (Selected is not { Status: CandidateStatus.Pending } candidate)
        {
            return;
        }

        IsResolving = true;
        ConfirmApproval = null;
        ResolutionError = null;
        try
        {
            Resolution = await _api.ResolveAsync(candidate.Id);
            Notice = "Comparison finished. No memory has been changed.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            ResolutionError = "Comparison is unavailable. The candidate may have been removed, or resolution is disabled on the API.";
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ResolutionError = Describe(ex);
        }
        finally { IsResolving = false; }
    });

    public void BeginReview(bool approve)
    {
        if (!IsBusy && Selected?.Status == CandidateStatus.Pending)
        {
            ConfirmApproval = approve;
        }
    }

    public void CancelReview() => ConfirmApproval = null;

    public Task ConfirmReviewAsync() => RunAsync(async () =>
    {
        if (Selected is not { Status: CandidateStatus.Pending } candidate || ConfirmApproval is not bool approve)
        {
            return;
        }
        ConfirmApproval = null;
        CandidateReviewOutcome result;
        try
        {
            result = await _api.ReviewAsync(candidate.Id, approve);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            var message = Describe(ex);
            try
            { await RefreshCoreAsync(); }
            catch (Exception refreshException) when (IsExpected(refreshException))
            {
                ClearSelection();
            }
            Error = message;
            return;
        }

        var expectedStatus = approve ? CandidateStatus.Approved : CandidateStatus.Rejected;
        if (result.Status != expectedStatus)
        {
            throw new InvalidDataException("Unexpected candidate review outcome.");
        }

        // Immediately prevent a second click on a candidate that was just reviewed.
        if (StatusFilter.HasValue && StatusFilter != result.Status)
        {
            Candidates = Candidates.Where(c => c.Id != candidate.Id).ToArray();
        }
        else
        {
            Candidates = Candidates.Select(c => c.Id == candidate.Id
                ? c with { Status = result.Status } : c).ToArray();
        }

        Notice = approve
            ? "Memory approved and saved. Open Memories to see it."
            : "Candidate rejected. No permanent memory was created.";
        ClearSelection();

        try
        { await RefreshCoreAsync(); }
        catch (Exception ex) when (IsExpected(ex))
        {
            Error = "The review succeeded, but refreshing the list failed. Refresh when the API is available.";
        }
    });

    private void ClearSelection()
    {
        SelectedId = null;
        Resolution = null;
        ResolutionError = null;
        ConfirmApproval = null;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        Notice = null;
        try
        { await action(); }
        catch (Exception ex) when (IsExpected(ex)) { Error = Describe(ex); }
        finally { IsBusy = false; }
    }

    private static bool IsExpected(Exception ex) =>
        ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException;

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Conflict } =>
            "The candidate was already reviewed or conflicts with an existing memory. Nothing was overwritten. Check the latest status and comparison report.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            "The candidate or endpoint was not found. Refresh to see the current list.",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
            "The API rejected the key. Check the launcher configuration.",
        HttpRequestException { StatusCode: HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout } =>
            "The configured model could not complete the check. The candidate is still pending.",
        HttpRequestException { StatusCode: not null } error =>
            $"The API returned HTTP {(int)error.StatusCode.Value}. Check the service logs.",
        OperationCanceledException => "The request timed out. Refresh to confirm the current candidate status.",
        HttpRequestException => "Cannot reach FoxMem. Check that the API is running.",
        _ => "The review response could not be read. Refresh to confirm the current candidate status."
    };
}
