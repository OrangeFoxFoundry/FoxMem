using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models;
using Anthropic.Models.Messages;
using Anthropic.Models.Models;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api;

/// <summary>
/// Sends chats to Claude with Anthropic's own package. It is here and not in FoxMem.Providers so that the launcher,
/// which also uses that project, does not include the package.
/// </summary>
internal sealed class AnthropicChatProvider : IOnlineChatProvider
{
    private const string Host = "api.anthropic.com";

    // Prices are from https://platform.claude.com/docs/en/about-claude/pricing on 28 December 2026.
    private static readonly ClaudeModel[] KnownModels =
    [
        new("claude-opus-5-6", "Claude Opus 5.6", Input: 4, CacheRead: 0.20m, Output: 20),
        new("claude-sonnet-5-6", "Claude Sonnet 5.6", Input: 2, CacheRead: 0.10m, Output: 10),
        new("claude-haiku-5-5", "Claude Haiku 5.5", Input: 0.10m, CacheRead: 0.01m, Output: 0.50m, LongPromptRate: 5),
        new("claude-fable-5-2", "Claude Fable 5.2", Input: 8, CacheRead: 0.20m, Output: 40)
    ];

    private readonly HttpClient _http;
    private readonly OnlineAccess _access;
    private readonly OnlineSpending _spending;
    private readonly ILogger<AnthropicChatProvider> _logger;

    /// <summary>The network handler must not follow redirects.</summary>
    public AnthropicChatProvider(HttpMessageHandler network, OnlineAccess access, OnlineSpending spending,
        ILogger<AnthropicChatProvider> logger)
    {
        _http = new HttpClient(new FixedAddressHandler(Host, network)) { Timeout = Timeout.InfiniteTimeSpan };
        _access = access;
        _spending = spending;
        _logger = logger;
    }

    public OnlineProvider Provider => OnlineProvider.Anthropic;

    public async Task<IReadOnlyList<OnlineModelName>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var page = await CreateClient().Models.List(new ModelListParams { Limit = 1000 }, cancellationToken);
            var available = page.Items.Select(m => m.ID).ToHashSet(StringComparer.Ordinal);
            return KnownModels.Where(m => available.Contains(m.Id))
                .Select(m => new OnlineModelName(m.Id, m.Name, new OnlinePrice(m.Input, m.Output))).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new HttpRequestException(Explain(ex));
        }
    }

    public async Task<HttpResponseMessage> ChatAsync(JsonObject request, bool reuseMessages, string? memories = null,
        CancellationToken cancellationToken = default)
    {
        if (KnownModels.FirstOrDefault(m => m.Id == OnlineChat.GetString(request["model"])) is not { } model ||
            OnlineChat.ReadMessages(request, memories) is not { } messages)
        {
            return OnlineChat.CreateError("FoxMem can't send this chat to Anthropic.");
        }

        // Hold the most this reply could cost aside until it ends, so the budget cannot be passed twice at once.
        var estimate = model.GetCost(new ClaudeUse(Input: OnlineChat.EstimatePrompt(messages, memories),
            Output: OnlineChat.MaxReplyTokens));
        var reservation = _spending.Reserve(estimate);

        IAsyncEnumerator<RawMessageStreamEvent>? events = null;
        try
        {
            events = CreateClient().Messages.CreateStreaming(
                    CreateParams(messages, model.Id, reuseMessages, memories), cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            // Nothing is sent until here, so a refused request fails before the reply starts.
            if (!await events.MoveNextAsync())
            {
                throw new InvalidDataException("The reply was empty.");
            }
        }
        catch (Exception ex)
        {
            if (events is not null)
            {
                await events.DisposeAsync();
            }

            // Nothing reached the model, so release the reservation without charging for it.
            OnlineChat.Settle(_spending, reservation, 0, _logger);

            if (ex is OperationCanceledException)
            {
                throw;
            }

            return OnlineChat.CreateError(Explain(ex));
        }

        var pipe = new Pipe();
        _ = CopyReplyAsync(events, pipe.Writer, model, reservation, estimate);
        return OnlineChat.CreateReply(pipe);
    }

    // A new client for each request means that a changed or removed key applies straight away.
    private AnthropicClient CreateClient() => new()
    {
        HttpClient = _http,
        ApiKey = _access.GetKey(Provider) ?? throw new InvalidOperationException("There is no API key."),
        AuthToken = null,
        BaseUrl = "https://" + Host,
        // A repeated request could be charged twice. The user can choose Retry instead.
        MaxRetries = 0
    };

    private static MessageCreateParams CreateParams(IReadOnlyList<(string Role, string Text)> chat, string model,
        bool reuseMessages, string? memories)
    {
        var system = chat.Where(m => m.Role == "system").Select(m => m.Text).ToArray();
        var messages = new List<MessageParam>();
        foreach (var (role, text) in chat.Where(m => m.Role != "system"))
        {
            messages.Add(role == "user" ? new UserMessageParam { Content = text }
                : new AssistantMessageParam { Content = text });
        }

        if (memories is not null)
        {
            // The next message sends this chat without these memories. Anthropic can only reuse what stays the same, so
            // what it keeps must end before them.
            messages[^1] = new UserMessageParam
            {
                Content = new List<ContentBlockParam>
                {
                    new TextBlockParam { Text = chat.Last(m => m.Role == "user").Text, CacheControl = reuseMessages ? new CacheControlEphemeral() : null },
                    new TextBlockParam { Text = memories }
                }
            };
        }

        // Without "fallbacks", a refused message is never passed to a model that the user did not choose.
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = OnlineChat.MaxReplyTokens,
            OutputConfig = new OutputConfig { Effort = Effort.Medium },
            Messages = messages
        };
        if (reuseMessages && memories is null)
        {
            // Anthropic keeps the chat for five minutes after each use, and charges less to read it again.
            parameters = parameters with { CacheControl = new CacheControlEphemeral() };
        }

        return system.Length == 0 ? parameters : parameters with { System = string.Join("\n\n", system) };
    }

    /// <summary>Rewrites Anthropic's events in the style that the gateway and the chat page use.</summary>
    private async Task CopyReplyAsync(IAsyncEnumerator<RawMessageStreamEvent> events, PipeWriter writer,
        ClaudeModel model, Guid reservation, decimal estimate)
    {
        var use = new ClaudeUse();
        var completed = false;
        try
        {
            await using (events)
            {
                do
                {
                    use = use.Add(events.Current);
                    if (Translate(events.Current, use, model) is { } chunk &&
                        !await OnlineChat.WriteAsync(writer, chunk))
                    {
                        // The user stopped the reply, or closed the page.
                        return;
                    }
                }
                while (await events.MoveNextAsync());

                completed = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await OnlineChat.WriteAsync(writer, OnlineChat.CreateErrorBody(Explain(ex)));
            completed = true;
        }
        finally
        {
            // A stopped reply never reports its thinking, so charge the full estimate for it. This comes first, so
            // that the chat page sees the new total as soon as the reply ends.
            OnlineChat.Settle(_spending, reservation, completed ? model.GetCost(use) : estimate, _logger);
            await writer.CompleteAsync();
        }
    }

    private static JsonObject? Translate(RawMessageStreamEvent item, ClaudeUse use, ClaudeModel model)
    {
        if (item.TryPickContentBlockStart(out var block) && block.ContentBlock.TryPickThinking(out _))
        {
            return OnlineChat.CreateThinkingChunk();
        }

        if (item.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
        {
            return OnlineChat.CreateChunk(new JsonObject { ["content"] = text.Text });
        }

        if (!item.TryPickDelta(out var end))
        {
            return null;
        }

        var reason = end.Delta.StopReason?.Raw() switch
        {
            null => null,
            "max_tokens" or "model_context_window_exceeded" => "length",
            "refusal" => "content_filter",
            _ => "stop"
        };
        return OnlineChat.CreateLastChunk(reason, use.Prompt, use.Output, end.Usage.OutputTokensDetails?.ThinkingTokens,
            model.GetCost(use));
    }

    /// <summary>
    /// Describes a problem in FoxMem's own words. Anthropic's text could repeat part of the key or the chat, so it is
    /// neither shown nor logged.
    /// </summary>
    private string Explain(Exception ex)
    {
        var status = (ex as AnthropicApiException)?.StatusCode;
        _logger.LogWarning("Anthropic request failed ({ErrorType}, HTTP {StatusCode}).", ex.GetType().Name,
            (int?)status);
        return ex switch
        {
            AnthropicEnforcedSpendLimitReachedException =>
                "Your Anthropic account has reached its monthly spending cap. Check your limits in the Claude Console.",
            AnthropicApiException => (int)status! switch
            {
                400 => "Anthropic rejected this request. You may have reached a spending limit that you set, or your " +
                    "account's data retention settings may not allow this model. Check the Claude Console.",
                401 => "Anthropic did not accept your API key. Add it again in the FoxMem launcher.",
                402 => "Anthropic reports a problem with your billing. Check your payment details in the Claude Console.",
                403 or 404 => "Your Anthropic API key can't use this model. Choose another model, or check what the " +
                    "key can use in the Claude Console.",
                413 => "This conversation is too long for Anthropic. Start a new chat.",
                429 => "Anthropic is limiting how much your account can send. Wait a minute, then retry. If this " +
                    "continues, check your limits in the Claude Console.",
                529 => "Anthropic is very busy. Wait a minute, then retry.",
                >= 500 => "Anthropic has a problem at its end. Wait a few minutes, then retry.",
                _ => "Anthropic rejected this request. Retry, or choose another model."
            },
            HttpRequestException or AnthropicIOException =>
                "FoxMem can't reach Anthropic. Check your internet connection, then retry.",
            _ => "Anthropic's reply was interrupted. Retry the message."
        };
    }

    /// <summary>
    /// Prices are in US dollars for a million tokens. LongPromptRate multiplies them all when a prompt is over 100,000
    /// tokens.
    /// </summary>
    private sealed record ClaudeModel(string Id, string Name, decimal Input, decimal CacheRead, decimal Output,
        decimal LongPromptRate = 1)
    {
        public decimal GetCost(ClaudeUse use) => (use.Prompt > 100_000 ? LongPromptRate : 1) / 1_000_000 *
            // Storing messages for reuse costs a quarter more than sending them.
            (use.Input * Input + use.CacheWrite * Input * 1.25m + use.CacheRead * CacheRead + use.Output * Output);
    }

    /// <summary>What a reply has used so far.</summary>
    private sealed record ClaudeUse(long Input = 0, long CacheWrite = 0, long CacheRead = 0, long Output = 0)
    {
        public long Prompt => Input + CacheWrite + CacheRead;

        public ClaudeUse Add(RawMessageStreamEvent item)
        {
            if (item.TryPickStart(out var start))
            {
                var usage = start.Message.Usage;
                return new ClaudeUse(usage.InputTokens, usage.CacheCreationInputTokens ?? 0,
                    usage.CacheReadInputTokens ?? 0, usage.OutputTokens);
            }

            if (item.TryPickDelta(out var end))
            {
                // These totals replace the earlier ones.
                return new ClaudeUse(end.Usage.InputTokens ?? Input, end.Usage.CacheCreationInputTokens ?? CacheWrite,
                    end.Usage.CacheReadInputTokens ?? CacheRead, end.Usage.OutputTokens);
            }

            // A stopped reply never gets its total, so count the text that arrived. Its thinking stays unknown.
            return item.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text)
                ? this with { Output = Output + Encoding.UTF8.GetByteCount(text.Text) * 2 / 5 } : this;
        }
    }
}
