using FoxMem.Api.Security;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api.Endpoints;

public static class ChatSummaryEndpoints
{
    private const string UserId = "local";
    private const string ErrorType = "online_provider_error";

    public static IEndpointRouteBuilder MapChatSummaryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/chat-sessions/{id:guid}/summary");
        group.MapPost("", CreateAsync);
        group.MapPut("/corrections", CorrectAsync);
        return app;
    }

    /// <summary>Summarises the earlier messages with the chat's own model. This only works for online models.</summary>
    private static async Task CreateAsync(Guid id, IChatSessionStore store,
        IEnumerable<IOnlineChatProvider> providers, OnlineAccess access, OnlineSpending spending, WebKey webKey,
        HttpContext context, ILoggerFactory loggerFactory)
    {
        var ct = context.RequestAborted;
        if (await store.GetAsync(UserId, id, ct) is not { } chat)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (OnlineModel.Parse(chat.Session.Model) is not { } model)
        {
            await GatewayEndpoints.WriteErrorAsync(context, 422, "Only chats with online models can be summarised.");
            return;
        }

        if (await GatewayEndpoints.FindOnlineProviderAsync(model, providers, access, spending, webKey, context)
            is not { } provider)
        {
            return;
        }

        if (ChatSummaryPlan.Create(chat.Messages.Select(m => new ChatPart(m.Sequence, m.Role, m.Content)),
            chat.Summary, access.Limits.SendTokens) is not { } plan)
        {
            await GatewayEndpoints.WriteErrorAsync(context, 422, "There is too little to summarise.");
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(9));
        try
        {
            var summary = await ChatSummariser.SummariseAsync(provider, model, plan, chat.Summary, timeout.Token);
            if (await store.SaveSummaryAsync(UserId, id, chat.Summary?.Through ?? 0, summary, ct))
            {
                // The saved one has the total cost and the latest corrections.
                await context.Response.WriteAsJsonAsync((await store.GetAsync(UserId, id, ct))?.Summary, ct);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status409Conflict;
        }
        catch (ChatSummaryException ex)
        {
            await GatewayEndpoints.WriteErrorAsync(context, 502, ex.Message, ErrorType);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The user stopped it, or closed the page.
        }
        catch (OperationCanceledException)
        {
            await GatewayEndpoints.WriteErrorAsync(context, 504, "The summary took too long.", ErrorType);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException
            or InvalidOperationException)
        {
            // The error could contain part of the chat, so only log its type.
            loggerFactory.CreateLogger("FoxMem.Summaries").LogWarning("A chat summary failed ({ErrorType}).",
                ex.GetType().Name);
            await GatewayEndpoints.WriteErrorAsync(context, 502, "The model could not write a summary.", ErrorType);
        }
    }

    public sealed record CorrectSummaryRequest(string? Corrections);

    private static async Task<IResult> CorrectAsync(Guid id, CorrectSummaryRequest request, IChatSessionStore store,
        CancellationToken ct)
    {
        var corrections = request.Corrections?.Trim() ?? "";
        if (corrections.Length > ChatSummary.MaxCorrectionsLength)
        {
            return Results.BadRequest(
                new { error = $"Corrections can be up to {ChatSummary.MaxCorrectionsLength:N0} characters." });
        }

        return await store.CorrectSummaryAsync(UserId, id, corrections, ct) ? Results.NoContent() : Results.NotFound();
    }
}
