using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Api.Endpoints;

public static class ChatSessionEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapChatSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/chat-sessions");
        group.MapGet("", ListAsync);
        group.MapPost("", CreateAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPut("/{id:guid}", RenameAsync);
        group.MapPut("/{id:guid}/model", ChangeModelAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapPost("/{id:guid}/messages", AppendAsync);
        group.MapPut("/{id:guid}/reply", ReplaceReplyAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(IChatSessionStore store, CancellationToken ct) =>
        Results.Ok(await store.ListAsync(UserId, ct));

    private static async Task<IResult> CreateAsync(CreateChatRequest request, IChatSessionStore store, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 512)
        {
            return Results.BadRequest(new { error = "A model identifier (up to 512 characters) is required." });
        }
        var session = await store.CreateAsync(UserId, request.Model.Trim(), ct);
        return Results.Created($"/api/chat-sessions/{session.Id}", session);
    }

    private static async Task<IResult> GetAsync(Guid id, IChatSessionStore store, CancellationToken ct)
    {
        var session = await store.GetAsync(UserId, id, ct);
        return session is null ? Results.NotFound() : Results.Ok(session);
    }

    /// <summary>ConfirmOnline means the user agreed to send this chat to the new model's provider.</summary>
    public sealed record ChangeModelRequest(string? Previous, string? Model, bool ConfirmOnline = false);

    private static async Task<IResult> ChangeModelAsync(
        Guid id, ChangeModelRequest request, IChatSessionStore store, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 512 ||
            string.IsNullOrWhiteSpace(request.Previous) || request.Previous.Length > 512)
        {
            return Results.BadRequest();
        }

        // The store checks Previous, so a wrong value cannot get around this.
        if (!request.ConfirmOnline && OnlineModel.FindNewRecipient(request.Previous, request.Model.Trim()) is not null)
        {
            return Results.Json(new { error = "Confirm that this chat may be sent to the online provider." },
                statusCode: StatusCodes.Status428PreconditionRequired);
        }

        if (await store.ChangeModelAsync(UserId, id, request.Previous, request.Model.Trim(), ct))
        {
            return Results.NoContent();
        }

        return await store.GetAsync(UserId, id, ct) is null ? Results.NotFound() : Results.Conflict();
    }

    private static async Task<IResult> RenameAsync(Guid id, RenameChatRequest request, IChatSessionStore store, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 160)
        {
            return Results.BadRequest(new { error = "A title (up to 160 characters) is required." });
        }
        return await store.RenameAsync(UserId, id, request.Title.Trim(), ct) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> DeleteAsync(Guid id, IChatSessionStore store, CancellationToken ct) =>
        await store.DeleteAsync(UserId, id, ct) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> AppendAsync(Guid id, AppendChatRequest request, IChatSessionStore store, CancellationToken ct)
    {
        if (request.ExpectedCount < 0 || request.Role is not ("user" or "assistant") ||
            string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > 262144 ||
            (request.Role == "user" && (request.IsPartial || request.Content.Length > 16000 ||
                request.Model is not null || request.Tokens is not null || request.Memories is not null)) ||
            !AreValidDetails(request.Model, request.Tokens, request.Memories))
        {
            return Results.BadRequest(new { error = "Invalid chat message." });
        }

        var result = await store.AppendAsync(UserId, id, request.ExpectedCount,
            request.Role, request.Content, request.IsPartial,
            new(request.Model, request.Tokens, request.Memories), ct);
        return DescribeSave(result);
    }

    private static async Task<IResult> ReplaceReplyAsync(
        Guid id, ReplaceReplyRequest request, IChatSessionStore store, CancellationToken ct)
    {
        if (request.Previous is not { } previous || string.IsNullOrWhiteSpace(request.Content) ||
            request.Content.Length > 262144 ||
            (request.Question is not null && (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 16000)) ||
            !AreValidDetails(request.Model, request.Tokens, request.Memories))
        {
            return Results.BadRequest(new { error = "Invalid chat reply." });
        }

        return DescribeSave(await store.ReplaceReplyAsync(
            UserId, id, previous, request.Question, request.Content, request.IsPartial,
            new(request.Model, request.Tokens, request.Memories), ct));
    }

    private static bool AreValidDetails(string? model, TokenUse? tokens, Guid[]? memories) =>
        (memories is null || (memories.Length <= MemoryContextBuilder.MaxMemories && OnlineModel.Parse(model) is not null)) &&
        (model is null || (!string.IsNullOrWhiteSpace(model) && model.Length <= 512)) &&
        tokens is null or { Input: >= 0, Output: >= 0, Reasoning: null or >= 0, Cost: null or (>= 0 and <= 1000) };

    private static IResult DescribeSave(ChatAppendResult result) => result.Status switch
    {
        ChatAppendStatus.Added => Results.Ok(result.Message),
        ChatAppendStatus.NotFound => Results.NotFound(),
        _ => Results.Conflict(new { error = "The conversation changed. Reload it before continuing." })
    };

    public sealed record CreateChatRequest(string? Model);
    public sealed record RenameChatRequest(string? Title);
    public sealed record AppendChatRequest(int ExpectedCount, string? Role, string? Content, bool IsPartial = false,
        string? Model = null, TokenUse? Tokens = null, Guid[]? Memories = null);
    public sealed record ReplaceReplyRequest(
        DateTimeOffset? Previous, string? Question, string? Content, bool IsPartial = false,
        string? Model = null, TokenUse? Tokens = null, Guid[]? Memories = null);
}
