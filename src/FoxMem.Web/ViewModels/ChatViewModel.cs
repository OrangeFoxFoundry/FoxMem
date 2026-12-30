using System.Text;
using FoxMem.Core.Models;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class ChatViewModel
{
    private readonly ChatApiClient _api;
    private readonly ModelApiClient _modelApi;
    private readonly FoxMemApiClient _memoryApi;
    private readonly Dictionary<int, MemoryOutcome> _outcomes = [];
    private readonly HashSet<int> _ownReplies = [];
    private string? _serverModel;
    private Func<Func<Task>, Task>? _sendAnyway;
    private bool _allowOverBudget;
    private bool _hasLocalModel;
    // What the user agreed to in this chat, and with which provider. It is not saved, so every chat starts without it.
    private (string? Provider, OnlineMemoryUse Use) _memoryConsent;
    // Sends the message that is waiting for an answer about memories.
    private Func<Func<Task>, Task>? _sendWaiting;
    // Whether the user chose not to summarise this chat, and whether it was over the limit then.
    private (bool Chosen, bool WasOverLimit) _declined;
    // The size of the instruction that ChatApiClient adds.
    private const int InstructionTokens = 250;

    public ChatViewModel(ChatApiClient api, ModelApiClient modelApi, FoxMemApiClient memoryApi)
    {
        _api = api;
        _modelApi = modelApi;
        _memoryApi = memoryApi;
    }

    public ChatSessionDto[] Sessions { get; private set; } = [];
    public ChatSessionDto? ActiveSession { get; private set; }
    public List<ChatMessageDto> Messages { get; } = [];
    public ChatProviderModel[] Models { get; private set; } = [];
    public string SelectedModel { get; private set; } = "";
    public string Search { get; set; } = "";
    public string Draft { get; set; } = "";
    /// <summary>The new text for the last message, or null when it is not being edited.</summary>
    public string? EditText { get; set; }
    /// <summary>A memory the user asked for. The reply waits until they save or dismiss it.</summary>
    public MemoryProposal? Proposal { get; private set; }
    public bool RetrieveMemory { get; set; } = true;
    public bool LearnMemory { get; set; } = true;
    /// <summary>What may be sent to the current online model. RetrieveMemory is only for local models.</summary>
    public OnlineMemoryUse OnlineMemories => Online is not { } online ? OnlineMemoryUse.Off
        : AlwaysSendsMemories(online) ? OnlineMemoryUse.Always
        : _memoryConsent.Provider == online.Provider ? _memoryConsent.Use : OnlineMemoryUse.Off;
    /// <summary>A question about sending memories to an online model. Nothing is sent until the user answers.</summary>
    public MemoryOffer? MemoryOffer { get; private set; }
    public bool CanChangeMemories => HasModel && !IsBusy && Proposal is null && PendingModel is null &&
        SummaryOffer is null && MemoryOffer is null;
    public bool IsBusy { get; private set; }
    public bool IsGenerating { get; private set; }
    /// <summary>Whether the model is reasoning and has not started its answer.</summary>
    public bool IsThinking { get; private set; }
    public string? Error { get; private set; }
    public string? ProviderError { get; private set; }
    public string? Status { get; private set; }
    public string CurrentResponse { get; private set; } = "";
    /// <summary>How many of the oldest messages were not sent for the latest reply. This is not saved.</summary>
    public int OmittedMessages { get; private set; }
    public bool HasUnansweredPrompt => Messages.LastOrDefault()?.Role == "user";
    public string CurrentModel => ActiveSession?.Model ?? SelectedModel;
    public bool HasModel => Models.Any(m => m.Id == CurrentModel);
    /// <summary>The model the server has loaded or is loading, when this chat would replace it.</summary>
    public ChatProviderModel? OtherServerModel => _serverModel == CurrentModel || Online is not null
        ? null : Models.FirstOrDefault(m => m.Id == _serverModel);
    /// <summary>The current model if it is online, or null if it runs on this computer.</summary>
    public OnlineModel? Online => OnlineModel.Parse(CurrentModel);
    /// <summary>A model that would send this chat to a new provider. It is not used until the user agrees.</summary>
    public ChatProviderModel? PendingModel { get; private set; }
    /// <summary>Says which online models could not be listed.</summary>
    public string? OnlineError { get; private set; }
    /// <summary>The user's limits and this month's spending, or null if they could not be checked.</summary>
    public OnlineLimitStatus? Limits { get; private set; }
    /// <summary>Whether the last message was not sent because this month's budget is used up.</summary>
    public bool IsOverBudget => _sendAnyway is not null;
    /// <summary>
    /// About how many tokens the next message would send, before FoxMem leaves any out. This uses the same estimate as
    /// the API.
    /// </summary>
    public int NextTokens => InstructionTokens + SentMessages.Sum(m => OnlineLimits.EstimateTokens(m.Content)) +
        (Summary is null ? 0 : OnlineLimits.EstimateTokens(Summary.Describe())) +
        (OnlineMemories == OnlineMemoryUse.Off ? 0 : OnlineLimits.MemoryTokens) +
        (string.IsNullOrWhiteSpace(Draft) ? 0 : OnlineLimits.EstimateTokens(Draft));
    /// <summary>About what sending the next message costs, without the reply. Reused messages can cost less.</summary>
    public decimal? NextCost => Limits is { } limits && Models.FirstOrDefault(m => m.Id == CurrentModel)?.Price is { } price
        ? Math.Min(NextTokens, limits.Limits.SendTokens) * price.Input / 1_000_000 : null;
    /// <summary>What this chat's replies and summaries cost, or null if none of them has an estimate.</summary>
    public decimal? ChatCost => _summary?.Cost is not null || Messages.Any(m => m.Tokens?.Cost is not null)
        ? Messages.Sum(m => m.Tokens?.Cost ?? 0) + (_summary?.Cost ?? 0) : null;
    private ChatSummary? _summary;
    /// <summary>
    /// What an online model gets instead of the earlier messages, or null. Local models still get the messages.
    /// </summary>
    public ChatSummary? Summary => Online is null ? null : _summary;
    /// <summary>Whether this chat has a summary, even if the current model does not use it.</summary>
    public bool HasSummary => _summary is not null;
    /// <summary>The messages that the summary does not cover.</summary>
    private IEnumerable<ChatMessageDto> SentMessages => Messages.Where(m => m.Sequence > (Summary?.Through ?? 0));
    /// <summary>What a new summary would cover, or null if there is too little to summarise.</summary>
    public ChatSummaryPlan? SummaryPlan => Online is null || Limits is null ? null : ChatSummaryPlan.Create(
        Messages.Select(m => new ChatPart(m.Sequence, m.Role, m.Content)), _summary, Limits.Limits.SendTokens);
    /// <summary>A question about summarising this chat. The next message waits for the answer.</summary>
    public SummaryOffer? SummaryOffer { get; private set; }
    public bool IsSummarising { get; private set; }
    public bool IsBudgetUsed => Limits is { } limits && limits.Spent >= limits.Limits.MonthlyBudget;
    public bool IsOverLimit => Limits is { } limits && NextTokens > limits.Limits.SendTokens;
    public bool CanOfferSummary => CanAct && EditText is null && !HasUnansweredPrompt && SummaryPlan is not null;
    private bool CanAct => HasModel && !IsBusy && Proposal is null && PendingModel is null && SummaryOffer is null &&
        MemoryOffer is null;
    public bool CanSend => CanAct && !HasUnansweredPrompt && EditText is null &&
        !string.IsNullOrWhiteSpace(Draft);
    public bool CanRegenerate => CanAct && EditText is null &&
        Messages.LastOrDefault()?.Role == "assistant";
    public ChatMessageDto? LastQuestion => Messages.LastOrDefault(m => m.Role == "user");
    public bool CanEdit => CanAct && EditText is null && LastQuestion is not null;
    public bool CanSendEdit => CanAct && !string.IsNullOrWhiteSpace(EditText) &&
        EditText.Trim() is { Length: <= 16000 } text && text != LastQuestion?.Content;

    /// <summary>
    /// What happened to a memory that this message asked for, or null when it did not ask or the chat was reopened.
    /// </summary>
    public MemoryOutcome? GetOutcome(ChatMessageDto message) => _outcomes.GetValueOrDefault(message.Sequence);

    /// <summary>Whether FoxMem wrote this reply instead of the model. This is not saved with the chat.</summary>
    public bool IsOwnReply(ChatMessageDto message) => _ownReplies.Contains(message.Sequence);

    public IEnumerable<ChatSessionDto> VisibleSessions => Sessions.Where(s =>
        string.IsNullOrWhiteSpace(Search) || s.Title.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase));

    private CancellationTokenSource? _generation;

    public Task InitializeAsync() => RunAsync(async () =>
    {
        await RefreshSessionsAsync();
        await RefreshModelsCoreAsync();
    });

    public Task RefreshAsync() => RunAsync(async () =>
    {
        await RefreshSessionsAsync();
        if (ActiveSession is not null)
        {
            await OpenCoreAsync(ActiveSession.Id);
        }

        await RefreshModelsCoreAsync();
    });

    private async Task RefreshModelsCoreAsync()
    {
        ChatProviderModel[] local = [];
        var online = GetOnlineModelsAsync();
        var problem = "You need a chat model before you can send messages.";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            local = await _api.GetModelsAsync(timeout.Token);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            problem = "No chat model is running. If you use your own model server, start it, then refresh.";
        }

        Models = [.. local, .. await online];
        if (!Models.Any(m => m.Id == SelectedModel))
        {
            // Never pick an online model for the user.
            SelectedModel = local.FirstOrDefault()?.Id ?? "";
        }

        ProviderError = Models.Length == 0 ? problem : null;
    }

    private async Task<ChatProviderModel[]> GetOnlineModelsAsync()
    {
        OnlineError = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var result = await _api.GetOnlineModelsAsync(timeout.Token);
            if (result.Failed is { Length: > 0 } failed)
            {
                OnlineError = $"Could not list the {string.Join(" or ", failed)} models. " +
                    "Check your connection and API key, then refresh.";
            }

            // Anything without the online prefix would be sent to a local model.
            return (result.Models ?? []).Where(m => OnlineModel.Parse(m.Id) is not null).ToArray();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // Local chat does not need this, so carry on without it.
            return [];
        }
    }

    /// <summary>Whether the user's settings always send memories to this model's provider.</summary>
    public bool AlwaysSendsMemories(OnlineModel model) => Limits?.AlwaysMemories?.Contains(model.Provider) == true;

    /// <summary>Warns the user before the online model gets any memories.</summary>
    public Task OfferMemoriesAsync() => !CanChangeMemories || Online is null ? Task.CompletedTask : RunAsync(async () =>
    {
        // The warning depends on whether a local model can check the memories, so look now.
        await RefreshServerModelAsync();
        MemoryOffer = new MemoryOffer(_hasLocalModel, IsWaiting: false);
    });

    /// <summary>Agrees to what <see cref="MemoryOffer"/> says, then sends the message that was waiting, if any.</summary>
    public Task AcceptMemoriesAsync(Func<Task> render) => AnswerMemoriesAsync(
        MemoryOffer is { HasLocalModel: true } ? OnlineMemoryUse.Checked : OnlineMemoryUse.Unchecked, render);

    /// <summary>Turns memories off in this chat, then sends the message that was waiting, if any.</summary>
    public Task DeclineMemoriesAsync(Func<Task> render) => AnswerMemoriesAsync(OnlineMemoryUse.Off, render);

    private Task AnswerMemoriesAsync(OnlineMemoryUse use, Func<Task> render)
    {
        if (IsBusy || MemoryOffer is null || Online is null)
        {
            return Task.CompletedTask;
        }

        _memoryConsent = (Online.Provider, use);
        var send = _sendWaiting;
        ClearMemoryOffer();
        return send?.Invoke(render) ?? Task.CompletedTask;
    }

    /// <summary>Closes the question without sending the message that was waiting.</summary>
    public void CancelMemories()
    {
        if (!IsBusy)
        {
            ClearMemoryOffer();
        }
    }

    public void StopMemories()
    {
        if (!CanChangeMemories)
        {
            return;
        }

        _memoryConsent = default;
        Status = Messages.Count == 0 ? null : "This chat won't send any more memories. Earlier replies may repeat " +
            "some, and they go with each message. To leave them behind, start a new chat.";
    }

    private void ClearMemoryOffer()
    {
        MemoryOffer = null;
        _sendWaiting = null;
    }

    private void ResetMemories()
    {
        ClearMemoryOffer();
        _memoryConsent = default;
    }

    private async Task RefreshLimitsAsync()
    {
        // The question about moving a chat online also depends on these.
        if (Online is null && PendingModel is null)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Limits = await _api.GetOnlineLimitsAsync(timeout.Token);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // The API still applies the limits, so chat carries on without showing them.
            Limits = null;
        }
    }

    /// <summary>Sends the message that the budget stopped. The next message asks again.</summary>
    public async Task SendAnywayAsync(Func<Task> render)
    {
        if (IsBusy || _sendAnyway is not { } send)
        {
            return;
        }

        _allowOverBudget = true;
        try
        {
            await send(render);
        }
        finally
        {
            _allowOverBudget = false;
        }
    }

    private async Task RefreshServerModelAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var status = await _modelApi.GetAsync(timeout.Token);
            _serverModel = status?.Loading?.Id ?? status?.Active;
            _hasLocalModel = status?.Active is not null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // This only drives a hint, so chat carries on without it.
            _serverModel = null;
            _hasLocalModel = false;
        }
    }

    public void NewChat()
    {
        if (IsBusy)
        {
            return;
        }

        ActiveSession = null;
        PendingModel = null;
        _sendAnyway = null;
        Messages.Clear();
        ClearProposals();
        ClearSummary();
        ResetMemories();
        CurrentResponse = "";
        OmittedMessages = 0;
        Draft = "";
        EditText = null;
        Error = null;
        Status = null;
    }

    public Task OpenAsync(Guid id) => RunAsync(() => OpenCoreAsync(id));

    private async Task OpenCoreAsync(Guid id)
    {
        var detail = await _api.GetAsync(id);
        if (id == ActiveSession?.Id)
        {
            ClearMemoryOffer();
        }
        else
        {
            ResetMemories();
        }

        ActiveSession = detail.Session;
        PendingModel = null;
        ClearProposals();
        Messages.Clear();
        Messages.AddRange(detail.Messages);
        ClearSummary();
        _summary = detail.Summary;
        Draft = "";
        EditText = null;
        CurrentResponse = "";
        OmittedMessages = 0;
    }

    public Task ChangeModelAsync(string model) => RunAsync(async () =>
    {
        // The conflict check may be using the current model.
        if (Proposal is not null || Models.FirstOrDefault(m => m.Id == model) is not { } next)
        {
            return;
        }

        PendingModel = null;
        if (CurrentModel == model)
        {
            return;
        }

        if (ActiveSession is null)
        {
            if (OnlineModel.Parse(model)?.Provider != Online?.Provider)
            {
                ResetMemories();
            }

            ClearMemoryOffer();
            SelectedModel = model;
            return;
        }

        if (Messages.Count > 0 && OnlineModel.FindNewRecipient(CurrentModel, model) is not null)
        {
            PendingModel = next;
            return;
        }

        await ChangeModelCoreAsync(model);
    });

    /// <summary>Agrees to send this chat to the provider of <see cref="PendingModel"/>.</summary>
    public Task ConfirmPendingModelAsync() => RunAsync(async () =>
    {
        if (PendingModel is { } model && ActiveSession is not null)
        {
            PendingModel = null;
            await ChangeModelCoreAsync(model.Id);
        }
    });

    public void CancelPendingModel()
    {
        if (!IsBusy)
        {
            PendingModel = null;
        }
    }

    private async Task ChangeModelCoreAsync(string model)
    {
        // The user has agreed by now, or there are no messages to send.
        await _api.ChangeModelAsync(ActiveSession!.Id, ActiveSession.Model, model, confirmOnline: true);
        if (OnlineModel.Parse(model)?.Provider != Online?.Provider)
        {
            ResetMemories();
        }

        ClearMemoryOffer();
        ActiveSession = ActiveSession with { Model = model };
        // The new model may have another price, or not need a summary. Retry asks again if it does.
        SummaryOffer = null;
        await RefreshSessionsAsync();
    }

    public Task RenameAsync(string title) => RunAsync(async () =>
    {
        if (ActiveSession is null)
        {
            return;
        }

        await _api.RenameAsync(ActiveSession.Id, title);
        ActiveSession = ActiveSession with { Title = title.Trim() };
        await RefreshSessionsAsync();
    });

    public Task DeleteAsync() => RunAsync(async () =>
    {
        if (ActiveSession is null)
        {
            return;
        }

        await _api.DeleteAsync(ActiveSession.Id);
        ActiveSession = null;
        PendingModel = null;
        ClearProposals();
        ClearSummary();
        ResetMemories();
        Messages.Clear();
        Draft = "";
        EditText = null;
        CurrentResponse = "";
        OmittedMessages = 0;
        await RefreshSessionsAsync();
    });

    public Task SendAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (HasUnansweredPrompt)
        {
            return;
        }

        var text = Draft.Trim();
        if (text.Length == 0 || text.Length > 16000)
        {
            return;
        }

        if (ActiveSession is null)
        {
            if (string.IsNullOrWhiteSpace(SelectedModel))
            {
                return;
            }

            ActiveSession = await _api.CreateAsync(SelectedModel);
        }

        var sessionId = ActiveSession.Id;
        var message = await _api.AppendAsync(sessionId, Messages.Count, "user", text, false);
        Messages.Add(message);
        Draft = "";
        await render();
        await AskOrGenerateAsync(render);
    });

    public Task RetryAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (HasUnansweredPrompt && ActiveSession is not null && Proposal is null && SummaryOffer is null &&
            MemoryOffer is null)
        {
            await AskOrGenerateAsync(render);
        }
    });

    private async Task AskOrGenerateAsync(Func<Task> render)
    {
        var message = Messages[^1];
        if (GetOutcome(message) is { } outcome && RememberPhrase.IsOnlyRequest(message.Content))
        {
            await WriteOwnReplyAsync(outcome, null);
            return;
        }

        if (GetOutcome(message) is null && RememberPhrase.Find(message.Content) is { } text)
        {
            // The message is already saved, so a new chat should be listed while FoxMem waits for an answer.
            await RefreshSessionsAsync();
            ActiveSession = Sessions.FirstOrDefault(s => s.Id == ActiveSession!.Id) ?? ActiveSession;
            await ProposeAsync(text, Messages.SkipLast(1), null, render);
            return;
        }

        if (NeedsSummary)
        {
            // Only go ahead without asking if it is one request that the budget allows.
            if (Limits!.Limits.LongChats == LongChatMode.Ask || IsBudgetUsed || SummaryPlan!.Batches.Count > 1)
            {
                SummaryOffer = new SummaryOffer(IsManual: false);
                return;
            }

            if (!await SummariseCoreAsync(isManual: false, render))
            {
                return;
            }
        }

        await GenerateAsync(render);
    }

    private bool NeedsSummary => Limits is { Limits: var limits } && limits.LongChats != LongChatMode.LeaveOut &&
        ChatSummaryPlan.IsNearLimit(NextTokens, limits.SendTokens) && SummaryPlan is not null &&
        // After a no, ask once more when messages would really be left out.
        (!_declined.Chosen || (!_declined.WasOverLimit && IsOverLimit));

    /// <summary>Shows what a summary would cost, for a user who wants one now.</summary>
    public void OfferSummary()
    {
        if (CanOfferSummary)
        {
            SummaryOffer = new SummaryOffer(IsManual: true);
        }
    }

    /// <summary>
    /// Agrees to <see cref="SummaryOffer"/>, then sends the message that was waiting. The offer says so if the budget
    /// is used up, so this agrees to go over it as well.
    /// </summary>
    public Task AcceptSummaryAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (SummaryOffer is not { } offer)
        {
            return;
        }

        _allowOverBudget = IsBudgetUsed;
        try
        {
            if (await SummariseCoreAsync(offer.IsManual, render) && !offer.IsManual)
            {
                await GenerateAsync(render);
            }
        }
        finally
        {
            _allowOverBudget = false;
        }
    });

    /// <summary>Sends the waiting message without a new summary.</summary>
    public Task DeclineSummaryAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (SummaryOffer is { } offer)
        {
            SummaryOffer = null;
            if (!offer.IsManual)
            {
                _declined = (true, IsOverLimit);
                await GenerateAsync(render);
            }
        }
    });

    /// <summary>Returns false if there is no new summary. The chat then stays as it was, and the user is asked.</summary>
    private async Task<bool> SummariseCoreAsync(bool isManual, Func<Task> render)
    {
        using var cts = new CancellationTokenSource();
        _generation = cts;
        SummaryOffer = null;
        IsSummarising = true;
        try
        {
            await render();
            _summary = await _api.SummariseAsync(ActiveSession!.Id, _allowOverBudget, cts.Token);
            _declined = default;
            // The count was for the messages as they were sent before.
            OmittedMessages = 0;
            return true;
        }
        catch (OperationCanceledException)
        {
            SummaryOffer = new SummaryOffer(isManual, (cts.IsCancellationRequested ? "Summary stopped." :
                "The summary took too long.") + $" {Online!.ProviderName} may still charge you for it.");
        }
        catch (OnlineBudgetException)
        {
            // The budget ran out in another tab. The offer says so once the limits are read again.
            SummaryOffer = new SummaryOffer(isManual);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            SummaryOffer = new SummaryOffer(isManual, Describe(ex));
        }
        finally
        {
            _generation = null;
            IsSummarising = false;
        }

        return false;
    }

    /// <summary>Saves the user's corrections, which go with the summary from now on.</summary>
    public Task CorrectSummaryAsync(string corrections) => RunAsync(async () =>
    {
        if (_summary is { } summary && ActiveSession is not null)
        {
            await _api.CorrectSummaryAsync(ActiveSession.Id, corrections);
            _summary = summary with { Corrections = corrections.Trim() };
            Status = "Corrections saved. They apply from your next message.";
        }
    });

    private void ClearSummary()
    {
        _summary = null;
        SummaryOffer = null;
        _declined = default;
    }

    private async Task ProposeAsync(string text, IEnumerable<ChatMessageDto> earlier, string? editedMessage,
        Func<Task> render)
    {
        if (text.Length == 0)
        {
            // "Save this" means the user's own words. A reply could be wrong.
            text = earlier.LastOrDefault(m => m.Role == "user")?.Content.Trim() ?? "";
        }

        await ShowProposalAsync(new MemoryProposal(text, editedMessage), render);
    }

    private async Task ShowProposalAsync(MemoryProposal proposal, Func<Task> render)
    {
        Proposal = proposal;
        if (proposal.EditText is not null || proposal.IsTooLong)
        {
            return;
        }

        await render();
        await FindSimilarAsync(proposal);
        if (proposal.SameText is null)
        {
            proposal.BeginCheck();
            proposal.Comparison = CompareAsync(proposal, CurrentModel, render);
        }
    }

    private async Task<bool> FindSimilarAsync(MemoryProposal proposal)
    {
        try
        {
            proposal.Apply(await _memoryApi.FindSimilarAsync(proposal.Text));
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            proposal.Error = "FoxMem could not look for similar memories.";
            return false;
        }
    }

    private async Task CompareAsync(MemoryProposal proposal, string model, Func<Task> render)
    {
        try
        {
            var report = await _api.CompareMemoryAsync(model, proposal.Text, proposal.Cancelled);
            if (proposal.Cancelled.IsCancellationRequested)
            {
                return;
            }

            if (report is null && OnlineModel.Parse(model) is not null)
            {
                proposal.SkipCheck();
            }
            else
            {
                proposal.Apply(report);
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            if (proposal.Cancelled.IsCancellationRequested)
            {
                return;
            }

            proposal.FailCheck();
        }

        await render();
    }

    public Task ApplyProposalEditAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (Proposal is { CanApplyEdit: true } proposal)
        {
            await ShowProposalAsync(proposal.ApplyEdit(), render);
        }
    });

    public Task SaveProposalAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (Proposal is not { CanSave: true } proposal)
        {
            return;
        }

        proposal.Error = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await _memoryApi.CreateMemoryAsync(new MemoryDto(Guid.Empty, null, proposal.Text, "semantic",
                DateTimeOffset.UtcNow, null, SourceConversationId: ActiveSession?.Id.ToString()), timeout.Token);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // The request may have arrived even though the answer did not. Look before offering to save again.
            if (!await FindSimilarAsync(proposal))
            {
                proposal.Error = "FoxMem could not confirm that the memory was saved. " +
                    "Check the Memories page before you try again.";
            }
            else if (proposal.SameText is null)
            {
                proposal.Error = "The memory was not saved. Try again.";
            }

            return;
        }

        await ContinueAsync(proposal, new MemoryOutcome(proposal.Text), render);
    });

    /// <summary>Continues without saving, or after finding that the same memory is already saved.</summary>
    public Task DismissProposalAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (Proposal is { } proposal)
        {
            await ContinueAsync(proposal, new MemoryOutcome(proposal.SameText?.Content, WasAlreadySaved: true), render);
        }
    });

    private async Task ContinueAsync(MemoryProposal proposal, MemoryOutcome outcome, Func<Task> render)
    {
        proposal.Cancel();
        Proposal = null;
        if (proposal.EditedMessage is { } question)
        {
            await (RememberPhrase.IsOnlyRequest(question)
                ? WriteOwnReplyAsync(outcome, question)
                : ReplaceAsync(question, outcome, render));
            return;
        }

        _outcomes[Messages[^1].Sequence] = outcome;
        await AskOrGenerateAsync(render);
    }

    /// <summary>
    /// Answers without the model when there is nothing else to reply to. This is instant and always true.
    /// </summary>
    private async Task WriteOwnReplyAsync(MemoryOutcome outcome, string? editedMessage)
    {
        var id = ActiveSession!.Id;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var reply = editedMessage is null
                ? await _api.AppendAsync(id, Messages.Count, "assistant", outcome.Reply, false, ct: timeout.Token)
                : await _api.ReplaceReplyAsync(id, Messages[^1].CreatedAt, editedMessage, outcome.Reply, false,
                    ct: timeout.Token);
            _ownReplies.Add(reply.Sequence);
        }
        catch (Exception ex) when (IsExpected(ex) && editedMessage is not null && outcome.SavedText is not null)
        {
            // The label belongs to the edited message, which was not kept.
            Status = "The memory was saved.";
            throw;
        }

        EditText = null;
        await ReloadAsync(id);
        _outcomes[LastQuestion!.Sequence] = outcome;
    }

    private async Task ReloadAsync(Guid id)
    {
        var detail = await _api.GetAsync(id);
        ActiveSession = detail.Session;
        Messages.Clear();
        Messages.AddRange(detail.Messages);
        _summary = detail.Summary;
        await RefreshSessionsAsync();
    }

    private void ClearProposals()
    {
        Proposal?.Cancel();
        Proposal = null;
        _outcomes.Clear();
        _ownReplies.Clear();
    }

    /// <summary>Writes the last reply again. The saved one stays until a finished reply replaces it.</summary>
    public Task RegenerateAsync(Func<Task> render) =>
        CanRegenerate ? RunAsync(() => ReplaceAsync(null, null, render)) : Task.CompletedTask;

    /// <summary>
    /// Sends <see cref="EditText"/> in place of the last message. The saved message and reply stay until a finished
    /// reply replaces them, and the text stays in the editor so that it can be sent again.
    /// </summary>
    public Task SendEditAsync(Func<Task> render) => !CanSendEdit ? Task.CompletedTask : RunAsync(async () =>
    {
        var question = EditText!.Trim();
        if (RememberPhrase.Find(question) is { } text)
        {
            await ProposeAsync(text, Messages.TakeWhile(m => m != LastQuestion), question, render);
            return;
        }

        await ReplaceAsync(question, null, render);
    });

    public void CancelEdit()
    {
        if (IsBusy)
        {
            return;
        }

        EditText = null;
        _sendAnyway = null;
        ClearMemoryOffer();
        Proposal?.Cancel();
        Proposal = null;
    }

    private async Task ReplaceAsync(string? question, MemoryOutcome? outcome, Func<Task> render)
    {
        var original = Messages.ToArray();
        var omitted = OmittedMessages;
        // The model must not see the old reply, as a bad one can set it off again.
        if (!HasUnansweredPrompt)
        {
            Messages.RemoveAt(Messages.Count - 1);
        }

        if (question is not null)
        {
            Messages[^1] = Messages[^1] with { Content = question };
        }

        try
        {
            await GenerateAsync(render, new Replacement(original[^1], question, outcome));
        }
        finally
        {
            if (HasUnansweredPrompt)
            {
                Messages.Clear();
                Messages.AddRange(original);
                OmittedMessages = omitted;
                if (outcome?.SavedText is not null)
                {
                    // The label belongs to the edited message, which was not kept.
                    Status = $"{Status} The memory was saved.".TrimStart();
                }
            }
            else
            {
                EditText = null;
                if (question is not null && LastQuestion is { } edited)
                {
                    _outcomes.Remove(edited.Sequence);
                    if (outcome is not null)
                    {
                        _outcomes[edited.Sequence] = outcome;
                    }
                }
            }
        }
    }

    /// <summary>What a new reply replaces. Last is the last saved message, which may not have a reply.</summary>
    private sealed record Replacement(ChatMessageDto Last, string? Question, MemoryOutcome? Outcome)
    {
        public ChatMessageDto? Reply => Last.Role == "assistant" ? Last : null;
        public string KeptStatus => (Question, Reply) switch
        {
            (null, _) => "The previous reply was kept.",
            (_, null) => "Your original message was kept.",
            _ => "Your original message and its reply were kept."
        };
    }

    public void Stop()
    {
        _generation?.Cancel();
        Proposal?.Cancel();
    }

    private async Task GenerateAsync(Func<Task> render, Replacement? replacement = null)
    {
        var previous = replacement?.Reply;
        // A complete reply means FoxMem has already had the chance to learn from this message, unless it was edited.
        // If the message asked for a memory, the user has already decided what to save from it.
        var learn = LearnMemory && (replacement?.Question is not null || previous is not { IsPartial: false }) &&
            RememberPhrase.Find(Messages[^1].Content) is null;
        var outcome = replacement?.Question is null ? GetOutcome(Messages[^1]) : replacement.Outcome;
        var session = ActiveSession!;
        var response = new StringBuilder();
        bool partial = false;
        bool reachedLimit = false;
        bool hasThought = false;
        TokenUseDto? tokens = null;
        Guid[]? memories = null;
        CurrentResponse = "";
        OmittedMessages = 0;
        var name = Models.FirstOrDefault(m => m.Id == session.Model)?.Name ?? session.Model;
        if (name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^5];
        }
        using var cts = new CancellationTokenSource();
        _generation = cts;
        IsGenerating = true;
        var lastRender = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await render();
            await foreach (var chunk in _api.StreamAsync(session.Model, name, SentMessages.ToArray(),
                RetrieveMemory, learn, outcome, Summary, _allowOverBudget, OnlineMemories, cts.Token))
            {
                if (chunk.OmittedMessages > 0)
                {
                    OmittedMessages = chunk.OmittedMessages;
                    await render();
                }
                reachedLimit |= chunk.ReachedLimit;
                hasThought |= chunk.IsThinking;
                tokens = chunk.Tokens ?? tokens;
                memories = chunk.Memories ?? memories;
                if (response.Length + chunk.Text.Length > 262144)
                {
                    throw new InvalidDataException("The response exceeded the storage limit.");
                }
                response.Append(chunk.Text);
                var isThinking = hasThought && response.Length == 0;
                if (isThinking != IsThinking)
                {
                    IsThinking = isThinking;
                    await render();
                }
                if (lastRender.ElapsedMilliseconds >= 60)
                {
                    CurrentResponse = response.ToString();
                    await render();
                    lastRender.Restart();
                }
            }
            if (previous is not null)
            {
                // The rest of a reply can arrive as Stop is pressed. Stop must still keep the old one.
                cts.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException)
        {
            partial = true;
            Status = cts.IsCancellationRequested ? "Response stopped." : "Response timed out.";
            if (Online is not null)
            {
                Status += $" {Online.ProviderName} may still charge you for it.";
            }
        }
        catch (OnlineBudgetException)
        {
            partial = true;
            Error = "Nothing was sent, because this month's budget for online models is used up.";
            _sendAnyway = SendAgain(replacement);
        }
        catch (OnlineMemoryException)
        {
            partial = true;
            Status = "Nothing was sent.";
            MemoryOffer = new MemoryOffer(HasLocalModel: false, IsWaiting: true);
            _sendWaiting = SendAgain(replacement);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            partial = true;
            Error = Describe(ex);
            if (ex is ChatReplyException { DiscardReply: true })
            {
                response.Clear();
            }
        }
        finally
        {
            _generation = null;
            IsGenerating = false;
            IsThinking = false;
        }

        CurrentResponse = response.ToString();
        if (string.IsNullOrWhiteSpace(CurrentResponse))
        {
            if (Error is null && Status is null)
            {
                Error = (reachedLimit, hasThought) switch
                {
                    (true, _) when Online is not null => "The model reached its length limit before it wrote an " +
                        "answer. Retry, or choose another model.",
                    (true, true) => "The model reached its length limit while thinking and did not write an answer. " +
                        "Retry, choose another model, or increase the context size if it is small.",
                    (true, false) => "The model reached its length limit before writing a reply. " +
                        "Increase the context size or retry.",
                    _ => "The model produced no visible text. Retry the last message."
                };
            }

            CurrentResponse = "";
            ReportMemories(memories);
            if (replacement is not null)
            {
                Status = $"{Status} {replacement.KeptStatus}".TrimStart();
                return;
            }
        }
        else if (previous is not null && (partial || (reachedLimit && !previous.IsPartial)))
        {
            CurrentResponse = "";
            ReportMemories(memories);
            if (!partial)
            {
                Status = "The new reply was cut off because it reached the length limit.";
            }

            Status = $"{Status} {replacement!.KeptStatus}".TrimStart();
            return;
        }
        else
        {
            if (reachedLimit)
            {
                partial = true;
                Status ??= "The reply was cut off because it reached the length limit.";
            }

            // Use a fresh timeout so that stopping the stream doesn't cancel persistence.
            using var saveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var saved = replacement is null
                ? await _api.AppendAsync(session.Id, Messages.Count,
                    "assistant", CurrentResponse, partial, session.Model, tokens, memories, saveTimeout.Token)
                : await _api.ReplaceReplyAsync(session.Id, replacement.Last.CreatedAt, replacement.Question,
                    CurrentResponse, partial, session.Model, tokens, memories, saveTimeout.Token);
            _ownReplies.Remove(saved.Sequence);
            Messages.Add(saved);
            CurrentResponse = "";
        }

        await ReloadAsync(session.Id);
    }

    private Func<Func<Task>, Task> SendAgain(Replacement? replacement) => replacement switch
    {
        null => RetryAsync,
        { Question: null } => RegenerateAsync,
        _ => SendEditAsync
    };

    /// <summary>Says that memories were sent when there is no saved reply to list them.</summary>
    private void ReportMemories(Guid[]? memories)
    {
        if (memories is { Length: > 0 } && Online is { } online)
        {
            Status = $"{Status} {online.ProviderName} may already have received " +
                $"{(memories.Length == 1 ? "1 memory" : $"{memories.Length} memories")} with this message.";
            Status = Status.TrimStart();
        }
    }

    private async Task RefreshSessionsAsync() => Sessions = await _api.ListAsync();

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        _sendAnyway = null;
        Error = null;
        Status = null;
        try
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                Error = Describe(ex);
            }
            await RefreshServerModelAsync();
            await RefreshLimitsAsync();
            if (SummaryPlan is null)
            {
                // The question needs the limits. Without it, the page offers to retry the message.
                SummaryOffer = null;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException
            or OperationCanceledException or ChatReplyException;

    private static string Describe(Exception ex) => ex switch
    {
        ChatReplyException => ex.Message,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict } =>
            "This chat changed in another tab. Refresh before continuing.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } =>
            "FoxMem rejected the API key. Check the launcher configuration.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } =>
            "This online model is not available. Check that it is on in Settings and that its key is in the launcher.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.UnprocessableEntity } =>
            "Model busy or unavailable. Check Models and retry once the server is idle.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest } =>
            "Request rejected. Check the model's context size and the API logs.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            "The conversation or model no longer exists. Start a new chat or refresh.",
        HttpRequestException { StatusCode: not null } error =>
            $"The API returned HTTP {(int)error.StatusCode.Value}. Check the service logs.",
        HttpRequestException => "Cannot reach FoxMem or the chat provider. Check that the services are running.",
        OperationCanceledException => "The request was cancelled or timed out.",
        InvalidDataException => "The provider returned an incomplete or invalid response.",
        IOException => "The response could not be read or saved. Refresh to check the saved conversation.",
        _ => "The provider returned an unexpected response. Check the service logs."
    };
}
