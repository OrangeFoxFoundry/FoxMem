using System.Text.Json.Nodes;
using FoxMem.Api.Contracts;
using FoxMem.Api.Security;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.ModelManagement;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api.Endpoints;

/// <summary>Suggests, applies and undoes the subject, type and tags of memories. The text never changes.</summary>
public static class MemoryCategoryEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapMemoryCategoryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/memories");
        group.MapPost("/categories", ApplyAsync);
        group.MapGet("/categories/undo", GetUndoAsync);
        group.MapPost("/categories/undo", UndoAsync);
        group.MapPost("/{id:guid}/suggest-categories", SuggestAsync);

        return app;
    }

    /// <summary>Asks the local chat model, unless the request names an online one. Nothing is stored.</summary>
    private static async Task<IResult> SuggestAsync(
        Guid id,
        SuggestCategoriesRequest request,
        IMemoryStore store,
        GeneralMemoryExtractionPolicy policy,
        IServiceProvider services,
        IHostApplicationLifetime lifetime,
        ILogger<IMemoryCategoriser> logger,
        HttpContext context,
        CancellationToken ct)
    {
        if (await store.GetAsync(UserId, id, ct) is not { } memory)
        {
            return Results.NotFound();
        }

        // Tags are easy to overlook, so they must not end up repeating a password. An online model must not see one.
        if (!policy.CanProcess(memory.Content))
        {
            return Results.Problem(title: "This memory can't be checked.",
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        if (OnlineModel.Parse(request.Model) is { } model)
        {
            await SuggestOnlineAsync(memory.Content, request, model, services, logger, context);
            return Results.Empty;
        }

        // FoxMem can run without local models.
        if (services.GetService<IMemoryCategoriser>() is not { } categoriser)
        {
            return NoModel();
        }

        IDisposable? lease;
        try
        {
            // A model can take minutes to load. Let it finish even if the user stops, as chat needs it too.
            lease = services.GetService<ModelRuntime>() is { } runtime
                ? await runtime.AcquireAsync(null, lifetime.ApplicationStopping)
                : null;
        }
        catch (Exception exception) when (MemoryResolutionEndpoints.IsExpected(exception) ||
            exception is OperationCanceledException)
        {
            logger.LogWarning("No local model for memory categories: {ExceptionType}.", exception.GetType().Name);
            return NoModel();
        }

        using (lease)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));

            try
            {
                return Results.Ok(await categoriser.SuggestAsync(memory.Content, request.GetSubjects(), timeout.Token));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Suggesting memory categories timed out.");
                return Results.Problem(title: "The model took too long.",
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (Exception exception) when (MemoryResolutionEndpoints.IsExpected(exception))
            {
                logger.LogWarning("Suggesting memory categories failed: {ExceptionType}.", exception.GetType().Name);
                return Results.Problem(title: "The model gave no usable suggestion.",
                    statusCode: StatusCodes.Status502BadGateway);
            }
        }
    }

    /// <summary>
    /// Sends one memory, and subjects that others use, to a provider that the user turned on. The web app asks the user
    /// before each run, and only it can get past the check for the web key.
    /// </summary>
    private static async Task SuggestOnlineAsync(string content, SuggestCategoriesRequest request, OnlineModel model,
        IServiceProvider services, ILogger logger, HttpContext context)
    {
        if (await GatewayEndpoints.FindOnlineProviderAsync(model, services.GetServices<IOnlineChatProvider>(),
            services.GetRequiredService<OnlineAccess>(), services.GetRequiredService<OnlineSpending>(),
            services.GetRequiredService<WebKey>(), context) is not { } provider)
        {
            return;
        }

        var ct = context.RequestAborted;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var subjects = request.GetSubjects()
                .Where(subject => !GeneralMemoryExtractionPolicy.MentionsSecret(subject.Replace('_', ' ')))
                .ToArray();
            var chat = new JsonObject
            {
                ["model"] = model.Name,
                ["messages"] = MemoryCategoryPrompt.CreateMessages(content, subjects)
            };
            using var response = await provider.ChatAsync(chat, reuseMessages: false, cancellationToken: timeout.Token);
            var reply = await OnlineChat.ReadReplyAsync(response, timeout.Token);
            if (reply.HasFailed)
            {
                // The rest of the run would most likely fail in the same way, so the page stops and shows this.
                await GatewayEndpoints.WriteErrorAsync(context, 502,
                    reply.Error ?? $"{model.ProviderName} could not reply.", "online_provider_error");
                return;
            }

            var categories = reply.FinishReason == "stop"
                ? MemoryCategoryPrompt.Read(reply.Text)
                : throw new InvalidDataException("The model did not finish its suggestion.");
            await Results.Ok(categories).ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The page was closed.
        }
        catch (OperationCanceledException)
        {
            await GatewayEndpoints.WriteErrorAsync(context, 504, "The model took too long.");
        }
        catch (Exception exception) when (MemoryResolutionEndpoints.IsExpected(exception))
        {
            // The error could contain part of the memory, so only log its type.
            logger.LogWarning("Suggesting memory categories online failed: {ExceptionType}.", exception.GetType().Name);
            await GatewayEndpoints.WriteErrorAsync(context, 502, "The model gave no usable suggestion.");
        }
    }

    private static IResult NoModel() =>
        Results.Problem(title: "No local model is ready.", statusCode: StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> ApplyAsync(ApplyCategoriesRequest request, IMemoryCategoryStore store,
        CancellationToken ct) =>
        request.Validate() is { Count: > 0 } errors
            ? Results.ValidationProblem(errors)
            : Results.Ok(new { changed = await store.ApplyAsync(UserId, request.RunId, request.ToChanges(), ct) });

    private static async Task<IResult> GetUndoAsync(IMemoryCategoryStore store, CancellationToken ct) =>
        Results.Ok(new { undo = await store.GetUndoAsync(UserId, ct) });

    private static async Task<IResult> UndoAsync(IMemoryCategoryStore store, CancellationToken ct) =>
        Results.Ok(new { restored = await store.UndoAsync(UserId, ct) });
}
