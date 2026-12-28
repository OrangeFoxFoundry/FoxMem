using System.Text;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;

namespace FoxMem.Web.ViewModels;

public sealed class ChatViewModel
{
    private readonly ChatApiClient _api;
    private readonly ModelApiClient _modelApi;
    private string? _serverModel;

    public ChatViewModel(ChatApiClient api, ModelApiClient modelApi)
    {
        _api = api;
        _modelApi = modelApi;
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
    public bool RetrieveMemory { get; set; } = true;
    public bool LearnMemory { get; set; } = true;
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
    public ChatProviderModel? OtherServerModel => _serverModel == CurrentModel
        ? null : Models.FirstOrDefault(m => m.Id == _serverModel);
    public bool CanSend => HasModel && !IsBusy && !HasUnansweredPrompt && EditText is null &&
        !string.IsNullOrWhiteSpace(Draft);
    public bool CanRegenerate => HasModel && !IsBusy && EditText is null &&
        Messages.LastOrDefault()?.Role == "assistant";
    public ChatMessageDto? LastQuestion => Messages.LastOrDefault(m => m.Role == "user");
    public bool CanEdit => HasModel && !IsBusy && EditText is null && LastQuestion is not null;
    public bool CanSendEdit => HasModel && !IsBusy && !string.IsNullOrWhiteSpace(EditText) &&
        EditText.Trim() is { Length: <= 16000 } text && text != LastQuestion?.Content;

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
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Models = await _api.GetModelsAsync(timeout.Token);
            if (!Models.Any(m => m.Id == SelectedModel))
            {
                SelectedModel = Models.FirstOrDefault()?.Id ?? "";
            }

            ProviderError = Models.Length == 0 ? "You need a chat model before you can send messages." : null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ProviderError = "No chat model is running. If you use your own model server, start it, then refresh.";
            Models = [];
            SelectedModel = "";
        }
    }

    private async Task RefreshServerModelAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var status = await _modelApi.GetAsync(timeout.Token);
            _serverModel = status?.Loading?.Id ?? status?.Active;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // This only drives a hint, so chat carries on without it.
            _serverModel = null;
        }
    }

    public void NewChat()
    {
        if (IsBusy)
        {
            return;
        }

        ActiveSession = null;
        Messages.Clear();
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
        ActiveSession = detail.Session;
        Messages.Clear();
        Messages.AddRange(detail.Messages);
        Draft = "";
        EditText = null;
        CurrentResponse = "";
        OmittedMessages = 0;
    }

    public Task ChangeModelAsync(string model) => RunAsync(async () =>
    {
        if (!Models.Any(m => m.Id == model) || CurrentModel == model)
        {
            return;
        }

        if (ActiveSession is null)
        {
            SelectedModel = model;
            return;
        }

        await _api.ChangeModelAsync(ActiveSession.Id, ActiveSession.Model, model);
        ActiveSession = ActiveSession with { Model = model };
        await RefreshSessionsAsync();
    });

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
        await GenerateAsync(render);
    });

    public Task RetryAsync(Func<Task> render) => RunAsync(async () =>
    {
        if (HasUnansweredPrompt && ActiveSession is not null)
        {
            await GenerateAsync(render);
        }
    });

    /// <summary>Writes the last reply again. The saved one stays until a finished reply replaces it.</summary>
    public Task RegenerateAsync(Func<Task> render) =>
        CanRegenerate ? ReplaceAsync(null, render) : Task.CompletedTask;

    /// <summary>
    /// Sends <see cref="EditText"/> in place of the last message. The saved message and reply stay until a finished
    /// reply replaces them, and the text stays in the editor so that it can be sent again.
    /// </summary>
    public Task SendEditAsync(Func<Task> render) =>
        CanSendEdit ? ReplaceAsync(EditText!.Trim(), render) : Task.CompletedTask;

    private Task ReplaceAsync(string? question, Func<Task> render) => RunAsync(async () =>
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
            await GenerateAsync(render, new Replacement(original[^1], question));
        }
        finally
        {
            if (HasUnansweredPrompt)
            {
                Messages.Clear();
                Messages.AddRange(original);
                OmittedMessages = omitted;
            }
            else
            {
                EditText = null;
            }
        }
    });

    /// <summary>What a new reply replaces. Last is the last saved message, which may not have a reply.</summary>
    private sealed record Replacement(ChatMessageDto Last, string? Question)
    {
        public ChatMessageDto? Reply => Last.Role == "assistant" ? Last : null;
        public string KeptStatus => (Question, Reply) switch
        {
            (null, _) => "The previous reply was kept.",
            (_, null) => "Your original message was kept.",
            _ => "Your original message and its reply were kept."
        };
    }

    public void Stop() => _generation?.Cancel();

    private async Task GenerateAsync(Func<Task> render, Replacement? replacement = null)
    {
        var previous = replacement?.Reply;
        // A complete reply means FoxMem has already had the chance to learn from this message, unless it was edited.
        var learn = LearnMemory && (replacement?.Question is not null || previous is not { IsPartial: false });
        var session = ActiveSession!;
        var response = new StringBuilder();
        bool partial = false;
        bool reachedLimit = false;
        bool hasThought = false;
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
            await foreach (var chunk in _api.StreamAsync(session.Model, name, Messages.ToArray(),
                RetrieveMemory, learn, cts.Token))
            {
                if (chunk.OmittedMessages > 0)
                {
                    OmittedMessages = chunk.OmittedMessages;
                    await render();
                }
                reachedLimit |= chunk.ReachedLimit;
                hasThought |= chunk.IsThinking;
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
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            partial = true;
            Error = Describe(ex);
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
                    (true, true) => "The model reached its length limit while thinking and did not write an answer. " +
                        "Retry, choose another model, or increase the context size if it is small.",
                    (true, false) => "The model reached its length limit before writing a reply. " +
                        "Increase the context size or retry.",
                    _ => "The model produced no visible text. Retry the last message."
                };
            }

            CurrentResponse = "";
            if (replacement is not null)
            {
                Status = $"{Status} {replacement.KeptStatus}".TrimStart();
                return;
            }
        }
        else if (previous is not null && (partial || (reachedLimit && !previous.IsPartial)))
        {
            CurrentResponse = "";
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
                    "assistant", CurrentResponse, partial, saveTimeout.Token)
                : await _api.ReplaceReplyAsync(session.Id, replacement.Last.CreatedAt, replacement.Question,
                    CurrentResponse, partial, saveTimeout.Token);
            Messages.Add(saved);
            CurrentResponse = "";
        }

        var detail = await _api.GetAsync(session.Id);
        ActiveSession = detail.Session;
        Messages.Clear();
        Messages.AddRange(detail.Messages);
        await RefreshSessionsAsync();
    }

    private async Task RefreshSessionsAsync() => Sessions = await _api.ListAsync();

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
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
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException
            or OperationCanceledException or ChatContextException;

    private static string Describe(Exception ex) => ex switch
    {
        ChatContextException => ex.Message,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict } =>
            "This chat changed in another tab. Refresh before continuing.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } =>
            "FoxMem rejected the API key. Check the launcher configuration.",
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
