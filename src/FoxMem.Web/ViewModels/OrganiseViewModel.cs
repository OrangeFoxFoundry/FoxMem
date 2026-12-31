using System.Net;
using System.Text.Json;
using FoxMem.Core.Models;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

/// <summary>Suggests categories for many memories, one at a time, and applies the ones the user accepts.</summary>
public sealed class OrganiseViewModel : IDisposable
{
    // Something is wrong with the model if it fails this many times in a row.
    private const int MaxFailures = 3;

    private readonly FoxMemApiClient _memoryApi;
    private readonly MemoryCategoryApiClient _api;
    private readonly ChatApiClient _chatApi;
    private CancellationTokenSource? _stop;
    private Guid _runId;
    private MemoryDto[] _memories = [];

    public OrganiseViewModel(FoxMemApiClient memoryApi, MemoryCategoryApiClient api, ChatApiClient chatApi)
    {
        _memoryApi = memoryApi;
        _api = api;
        _chatApi = chatApi;
    }

    public bool IsLoading { get; private set; }
    public bool IsRunning { get; private set; }
    public bool IsSaving { get; private set; }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }

    /// <summary>What online models have cost this month, after a run that used one.</summary>
    public string? Spending { get; private set; }

    /// <summary>Also suggests new categories for memories that already have a subject.</summary>
    public bool IncludeAll { get; private set; }

    public int UncategorisedCount => _memories.Count(IsUncategorised);
    public int MemoryCount => _memories.Length;
    public int TargetCount => IncludeAll ? MemoryCount : UncategorisedCount;

    public int Checked { get; private set; }
    public int Total { get; private set; }
    public int Unchanged { get; private set; }

    public List<CategorySuggestion> Suggestions { get; } = [];

    /// <summary>Memories that the model could not suggest anything for, with the reason.</summary>
    public List<(MemoryDto Memory, string Reason)> Skipped { get; } = [];

    public MemoryCategoryUndoDto? Undo { get; private set; }

    /// <summary>The online models that the user could choose. Empty unless a provider is on in Settings.</summary>
    public ChatProviderModel[] OnlineModels { get; private set; } = [];

    /// <summary>Says which online models could not be listed.</summary>
    public string? OnlineError { get; private set; }

    /// <summary>The chosen online model, or null for the local one. Each visit to the page starts with the local one.</summary>
    public ChatProviderModel? Model { get; private set; }
    public OnlineModel? Online => OnlineModel.Parse(Model?.Id);

    /// <summary>A question about sending memories to an online model. Nothing is sent until the user agrees.</summary>
    public OrganiseOffer? Offer { get; private set; }

    /// <summary>Whether the user stopped an online run that is still waiting for its last reply.</summary>
    public bool IsStopping => IsRunning && _stop is { IsCancellationRequested: true };

    /// <summary>This only finds out what the user could choose. No memory is sent.</summary>
    public async Task LoadOnlineModelsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var result = await _chatApi.GetOnlineModelsAsync(timeout.Token);
            // Anything without the online prefix would use the local model.
            OnlineModels = (result.Models ?? []).Where(m => OnlineModel.Parse(m.Id) is not null).ToArray();
            OnlineError = result.Failed is { Length: > 0 } failed
                ? $"Could not list the {string.Join(" or ", failed)} models."
                : null;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            OnlineError = "Could not list online models.";
        }
    }

    public void ChooseModel(string? id)
    {
        if (!IsRunning)
        {
            Model = OnlineModels.FirstOrDefault(m => m.Id == id);
            Offer = null;
        }
    }

    public void ChooseScope(bool includeAll)
    {
        if (!IsRunning)
        {
            IncludeAll = includeAll;
            // The question names a number of memories, so it no longer fits.
            Offer = null;
        }
    }

    public Task LoadAsync() => RunAsync(async () =>
    {
        IsLoading = true;
        try
        {
            await RefreshAsync();
        }
        finally
        {
            IsLoading = false;
        }
    });

    /// <summary>Starts with the local model. With an online one, this only asks the user first.</summary>
    public Task StartAsync(Func<Task> render) => Online is null ? SuggestAsync(null, render) : OfferAsync();

    /// <summary>Sends the memories that <see cref="Offer"/> describes, and no others.</summary>
    public Task AcceptOfferAsync(Func<Task> render) => Offer is { } offer && Online is not null
        ? SuggestAsync(offer, render) : Task.CompletedTask;

    public void CancelOffer() => Offer = null;

    private Task OfferAsync() => IsRunning ? Task.CompletedTask : RunAsync(async () =>
    {
        Offer = null;
        await RefreshAsync();
        var limits = await _chatApi.GetOnlineLimitsAsync();
        var targets = FindTargets();
        if (targets.Length > 0)
        {
            Offer = new OrganiseOffer(targets.Select(memory => memory.Id).ToHashSet(), EstimateCost(targets),
                limits.Spent >= limits.Limits.MonthlyBudget);
        }
    });

    private async Task SuggestAsync(OrganiseOffer? offer, Func<Task> render)
    {
        if (IsRunning || IsSaving || IsLoading)
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        _stop = stop;
        _runId = Guid.NewGuid();
        IsRunning = true;
        Offer = null;
        Error = Notice = null;
        Suggestions.Clear();
        Skipped.Clear();
        Checked = Unchanged = Total = 0;
        Spending = null;

        try
        {
            await RefreshAsync();
            // The user only agreed to send the memories that were there when they were asked.
            var targets = FindTargets().Where(memory => offer?.Memories.Contains(memory.Id) != false).ToArray();
            Total = targets.Length;
            await render();
            await SuggestAsync(targets, offer, render, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Notice = "Stopped. You can still use the suggestions below.";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Error = Describe(exception);
        }
        finally
        {
            _stop = null;
            IsRunning = false;
        }

        if (offer is not null)
        {
            await DescribeSpendingAsync();
        }
    }

    public void Stop() => _stop?.Cancel();

    public Task ApplyAsync(CategorySuggestion suggestion) => ApplyAsync([suggestion]);

    public Task ApplyAllAsync() => ApplyAsync([.. Suggestions]);

    public void Skip(CategorySuggestion suggestion)
    {
        if (!IsSaving)
        {
            Suggestions.Remove(suggestion);
        }
    }

    /// <summary>
    /// Whether another memory or suggestion has the same subject. FoxMem doesn't approve a candidate whose subject is
    /// taken, so sharing one can block later suggestions.
    /// </summary>
    public bool IsShared(CategorySuggestion suggestion) =>
        Suggestions.Any(other => other != suggestion && IsSame(other.Subject, suggestion.Subject)) ||
        _memories.Any(memory => memory.Id != suggestion.Memory.Id && IsSame(memory.Subject, suggestion.Subject) &&
            Suggestions.All(other => other.Memory.Id != memory.Id));

    public Task UndoAsync() => RunAsync(async () =>
    {
        var restored = await _api.UndoAsync();
        await RefreshAsync();
        Notice = $"{Count(restored)} went back to the earlier categories.";
    });

    public void Dispose() => _stop?.Cancel();

    private MemoryDto[] FindTargets() =>
        _memories.Where(memory => IncludeAll || IsUncategorised(memory)).ToArray();

    /// <summary>
    /// Estimates a run's cost, or returns null if the price isn't known. Each memory goes with FoxMem's instructions,
    /// which are about 900 tokens, and up to 60 subjects. The reply is short, but the model may think first.
    /// </summary>
    private decimal? EstimateCost(MemoryDto[] targets)
    {
        const int Instructions = 900;
        const int Subjects = 60 * 10;
        const int Reply = 600;

        return Model?.Price is not { } price ? null
            : targets.Sum(memory => (Instructions + Math.Min(Subjects, _memories.Length * 10) +
                OnlineLimits.EstimateTokens(memory.Content)) * price.Input + Reply * price.Output) / 1_000_000;
    }

    /// <summary>The total comes from the API, as it also counts replies that could not be used.</summary>
    private async Task DescribeSpendingAsync()
    {
        try
        {
            var limits = await _chatApi.GetOnlineLimitsAsync();
            Spending = $"Online models have cost {Money.Describe(limits.Spent)} this month.";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Settings shows the total too.
        }
    }

    private async Task SuggestAsync(MemoryDto[] targets, OrganiseOffer? offer, Func<Task> render, CancellationToken ct)
    {
        // A reply that is cut off can still be charged in full, so an online run stops after the current memory.
        var (model, overBudget) = offer is null ? (null, false) : (Model!.Id, offer.IsOverBudget);
        var requestToken = offer is null ? ct : CancellationToken.None;
        var failures = 0;
        foreach (var memory in targets)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var categories = await _api.SuggestAsync(memory.Id, SubjectsInUse(memory), requestToken, model,
                    overBudget);
                failures = 0;
                if (IsUnchanged(memory, categories))
                {
                    Unchanged++;
                }
                else
                {
                    Suggestions.Add(new CategorySuggestion(memory, categories));
                }
            }
            catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound)
            {
                // Deleted while this was running.
            }
            catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.UnprocessableEntity)
            {
                Skipped.Add((memory, "It's too long, or it mentions a password or key."));
            }
            catch (HttpRequestException exception) when (exception.StatusCode is
                HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
            {
                Skipped.Add((memory, "The model gave no usable suggestion."));
                if (++failures == MaxFailures)
                {
                    Error = "The model failed several times in a row, so FoxMem stopped. Try again, or choose " +
                        (offer is null ? "another model on the Models page." : "another model.");
                    return;
                }
            }

            Checked++;
            await render();
        }
    }

    private Task ApplyAsync(CategorySuggestion[] suggestions) => suggestions.Length == 0
        ? Task.CompletedTask
        : RunAsync(async () =>
        {
            var changes = suggestions.Select(suggestion => suggestion.ToChange()).ToArray();
            var changed = (await _api.ApplyAsync(_runId, changes)).ToHashSet();
            Suggestions.RemoveAll(suggestion => suggestions.Contains(suggestion));
            _memories = _memories.Select(memory =>
                changed.Contains(memory.Id) && Array.Find(changes, change => change.Id == memory.Id) is { } change
                    ? memory with { Subject = change.Subject, Type = change.Type, Tags = change.Tags }
                    : memory).ToArray();
            Undo = await _api.GetUndoAsync();
            var left = suggestions.Length - changed.Count;
            Notice = $"{Count(changed.Count)} updated." + (left == 0 ? "" :
                $" {Count(left)} already matched or changed in the meantime, so FoxMem left {(left == 1 ? "it" : "them")} alone.");
        });

    private async Task RefreshAsync()
    {
        var now = DateTimeOffset.UtcNow;
        _memories = (await _memoryApi.GetMemoriesAsync())
            .Where(memory => memory.ExpiresAt is not { } expires || expires > now)
            .ToArray();
        Undo = await _api.GetUndoAsync();
    }

    /// <summary>The user can review suggestions while more arrive, but only one save runs at a time.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (IsSaving)
        {
            return;
        }

        IsSaving = true;
        Error = Notice = null;
        try
        {
            await action();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Error = Describe(exception);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>The newest suggestions come first, as the API only passes some of them to the model.</summary>
    private IEnumerable<string> SubjectsInUse(MemoryDto target) => Suggestions
        .Select(suggestion => suggestion.Subject)
        .Reverse()
        .Concat(_memories.Where(memory => memory.Id != target.Id).Select(memory => memory.Subject).OfType<string>())
        .Where(subject => !string.IsNullOrWhiteSpace(subject))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool IsUncategorised(MemoryDto memory) => string.IsNullOrWhiteSpace(memory.Subject);

    private static bool IsUnchanged(MemoryDto memory, MemoryCategoriesDto categories) =>
        memory.Subject == categories.Subject && memory.Type == categories.Type &&
        (memory.Tags ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(categories.Tags);

    private static bool IsSame(string? first, string? second) => !string.IsNullOrWhiteSpace(first) &&
        string.Equals(first.Trim(), second?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Count(int count) => count == 1 ? "1 memory" : $"{count} memories";

    private static bool IsExpected(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException
            or ChatReplyException or OnlineBudgetException;

    private static string Describe(Exception exception) => exception switch
    {
        // The API wrote this message itself, so it is safe to show.
        ChatReplyException => $"{exception.Message} FoxMem stopped, and you can still use any suggestions below.",
        OnlineBudgetException => "This month's budget for online models is used up, so FoxMem stopped. Accept the " +
            "suggestions you want before you start again.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
            "This online model is not available. Check that it is on in Settings and that its key is in the launcher.",
        HttpRequestException { StatusCode: HttpStatusCode.ServiceUnavailable } =>
            "No local model is ready. Load one on the Models page, then try again.",
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } =>
            "Check the subject and tags. Use up to 32 tags of 100 characters each.",
        HttpRequestException { StatusCode: { } status } => $"The API returned HTTP {(int)status}.",
        HttpRequestException => "The FoxMem API could not be reached.",
        OperationCanceledException => "The API request timed out. Refresh the page to see what was saved.",
        _ => "The API returned an unexpected response."
    };
}

/// <summary>
/// Asks whether to send these memories to an online model. Cost is a rough estimate in US dollars, or null if the price
/// isn't known. IsOverBudget means that this month's budget is already used up.
/// </summary>
public sealed record OrganiseOffer(IReadOnlySet<Guid> Memories, decimal? Cost, bool IsOverBudget);

/// <summary>Suggested categories that the user can change before accepting them.</summary>
public sealed class CategorySuggestion
{
    public CategorySuggestion(MemoryDto memory, MemoryCategoriesDto categories)
    {
        Memory = memory;
        Subject = categories.Subject ?? "";
        Type = categories.Type;
        Tags = string.Join(", ", categories.Tags);
    }

    public MemoryDto Memory { get; }
    public string Subject { get; set; }
    public string Type { get; set; }
    public string Tags { get; set; }

    public MemoryCategoryChangeDto ToChange() => new(
        Memory.Id,
        Memory.UpdatedAt,
        Type,
        string.IsNullOrWhiteSpace(Subject) ? null : Subject.Trim(),
        Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
