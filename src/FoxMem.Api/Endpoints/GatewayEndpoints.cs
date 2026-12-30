using FoxMem.ModelManagement;
using System.Text.Json.Nodes;
using FoxMem.Application.Memory;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;
using Microsoft.AspNetCore.Http.Features;
using FoxMem.Api.BackgroundServices;
using FoxMem.Api.Security;

namespace FoxMem.Api.Endpoints;

public static class GatewayEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapGatewayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1");

        group.MapGet("/models", GetModelsAsync);
        group.MapPost("/chat/completions", ChatAsync).AddEndpointFilter(LoadChatModelAsync);

        return app;
    }

    private static async ValueTask<object?> LoadChatModelAsync(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        // An online chat must not load a local model or replace the one that is loaded.
        if (OnlineModel.Parse(GetString(invocation.GetArgument<JsonObject>(0)["model"])) is not null)
        {
            return await next(invocation);
        }

        var runtime = context.RequestServices.GetService<ModelRuntime>();
        if (runtime == null)
        {
            return await next(invocation);
        }

        var request = invocation.GetArgument<JsonObject>(0);
        if (GetString(request["model"]) is not { Length: > 0 } model ||
            request["messages"] is not JsonArray { Count: > 0 })
        {
            return Results.BadRequest();
        }

        IDisposable lease;
        try
        {
            lease = await runtime.AcquireAsync(model, context.RequestAborted);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(ex.Message, statusCode: 422);
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(504);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or TimeoutException or System.Text.Json.JsonException)
        {
            return Results.Problem("Unable to load the selected model.", statusCode: 503);
        }

        using (lease)
        {
            return await next(invocation);
        }
    }

    private static Task GetModelsAsync(ILlmProvider provider, HttpContext context)
    {
        return ForwardAsync(context, ct => provider.GetModelsAsync(ct));
    }

    private static async Task ChatAsync(
        JsonObject request,
        MemoryContextBuilder memoryBuilder,
        ILlmProvider provider,
        IEnumerable<IOnlineChatProvider> onlineProviders,
        OnlineAccess onlineAccess,
        OnlineSpending onlineSpending,
        WebKey webKey,
        OnlineMemorySelector memorySelector,
        MemoryLearningQueue learningQueue,
        HttpContext context,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (request["messages"] is not JsonArray messages || messages.Count == 0)
        {
            await WriteErrorAsync(context, 400, "A non-empty messages array is required.");

            return;
        }

        var model = GetString(request["model"]);
        if (OnlineModel.Parse(model) is { } online)
        {
            await ChatOnlineAsync(request, online, onlineProviders, onlineAccess, onlineSpending, webKey,
                memorySelector, context);

            return;
        }

        var learningText = messages[messages.Count - 1] is JsonObject finalMessage &&
        GetString(finalMessage["role"]) == "user"
        ? GetString(finalMessage["content"]) : null;

        var latestUserMessage = messages
            .OfType<JsonObject>()
            .LastOrDefault(message => GetString(message["role"]) == "user");

        var query = ExtractText(latestUserMessage?["content"]);

        var retrieveMemory = !string.Equals(
            context.Request.Headers["X-FoxMem-Retrieve"].ToString(), "false",
            StringComparison.OrdinalIgnoreCase) && !string.Equals(
            context.Request.Headers["X-Engram-Retrieve"].ToString(), "false",
            StringComparison.OrdinalIgnoreCase);
        var learnMemory = !string.Equals(
            context.Request.Headers["X-FoxMem-Learn"].ToString(), "false",
            StringComparison.OrdinalIgnoreCase) && !string.Equals(
            context.Request.Headers["X-Engram-Learn"].ToString(), "false",
            StringComparison.OrdinalIgnoreCase);

        var memoryContext = retrieveMemory
            ? await memoryBuilder.BuildAsync(UserId, query, cancellationToken)
            : string.Empty;

        if (!string.IsNullOrWhiteSpace(memoryContext))
        {
            if (messages[0] is JsonObject first && GetString(first["role"]) == "system")
            {
                var existing = GetString(first["content"]);

                if (existing is null)
                {
                    await WriteErrorAsync(context, 400, "System message must contain plain text.");

                    return;
                }

                first["content"] =
                    $"{existing}\n\n{memoryContext}";
            }
            else
            {
                messages.Insert(0, new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = memoryContext
                });
            }

            loggerFactory
                .CreateLogger("FoxMem.Gateway")
                .LogInformation("Injected {CharacterCount} characters of memory context.", memoryContext.Length);
        }

        // Trimming is opt-in so that other API clients never lose messages without knowing.
        if (string.Equals(context.Request.Headers["X-FoxMem-Trim"].ToString(), "true",
            StringComparison.OrdinalIgnoreCase))
        {
            if (!await ReportOmittedAsync(context,
                await ChatContextTrimmer.TrimAsync(request, provider, cancellationToken)))
            {
                return;
            }
        }

        var forwarded = await ForwardAsync(context, ct => provider.ChatAsync(request, ct));

        if (forwarded && learnMemory && learningQueue.Enabled && !string.IsNullOrWhiteSpace(model) &&
            !string.IsNullOrWhiteSpace(learningText) &&
            learningText.Length <= 4000)
        {
            var queued = learningQueue.TryEnqueue(new MemoryLearningJob(UserId, model, learningText));

            if (!queued)
            {
                loggerFactory
                    .CreateLogger("FoxMem.Gateway")
                    .LogWarning("Memory learning queue is full.");
            }
        }
    }

    /// <summary>
    /// Sends a chat to an online provider that the user turned on. Memories are only added if the user allowed it, and
    /// nothing is learned.
    /// </summary>
    private static async Task ChatOnlineAsync(JsonObject request, OnlineModel model,
        IEnumerable<IOnlineChatProvider> providers, OnlineAccess access, OnlineSpending spending, WebKey webKey,
        OnlineMemorySelector memorySelector, HttpContext context)
    {
        if (await FindOnlineProviderAsync(model, providers, access, spending, webKey, context) is not { } provider)
        {
            return;
        }

        var use = ReadMemoryUse(context);
        if (use == OnlineMemoryUse.Always && !access.AlwaysSendsMemories(provider.Provider))
        {
            // Another tab turned the setting off. The page shows this message as it is.
            await WriteErrorAsync(context, 428, "Memories are no longer always sent, so nothing was sent. " +
                "Retry to send your message without them.", "online_provider_error");

            return;
        }

        string? memories = null;
        IReadOnlyList<Memory> sent = [];
        if (use != OnlineMemoryUse.Off)
        {
            var query = request["messages"]!.AsArray()[^1] is JsonObject last && GetString(last["role"]) == "user"
                ? ExtractText(last["content"]) : "";
            if (await memorySelector.FindAsync(UserId, query, allowUnchecked: use != OnlineMemoryUse.Checked,
                context.RequestAborted) is not { } found)
            {
                await WriteErrorAsync(context, 428, "No local model is loaded to check which memories are related.",
                    "online_memories_unchecked");

                return;
            }

            (var text, sent) = MemoryContextBuilder.DescribeOnline(found);
            memories = sent.Count == 0 ? null : text;
        }

        var limits = access.Limits;
        request["model"] = model.Name;
        if (await ReportOmittedAsync(context, ChatContextTrimmer.Trim(request, limits.SendTokens,
            use == OnlineMemoryUse.Off ? 0 : OnlineLimits.MemoryTokens)))
        {
            if (use != OnlineMemoryUse.Off)
            {
                // This is set even if the reply fails, as the provider may have received them by then.
                context.Response.Headers["X-FoxMem-Memories"] =
                    sent.Count == 0 ? "none" : string.Join(',', sent.Select(memory => memory.Id));
            }

            await ForwardAsync(context, ct => provider.ChatAsync(request, limits.ReuseMessages, memories, ct));
        }
    }

    // Only names count, so a missing or unknown value sends nothing.
    private static OnlineMemoryUse ReadMemoryUse(HttpContext context) =>
        context.Request.Headers["X-FoxMem-Online-Memories"].ToString() switch
        {
            nameof(OnlineMemoryUse.Checked) => OnlineMemoryUse.Checked,
            nameof(OnlineMemoryUse.Unchecked) => OnlineMemoryUse.Unchecked,
            nameof(OnlineMemoryUse.Always) => OnlineMemoryUse.Always,
            _ => OnlineMemoryUse.Off
        };

    /// <summary>Returns null after sending an error, if this request may not use the online model.</summary>
    internal static async Task<IOnlineChatProvider?> FindOnlineProviderAsync(OnlineModel model,
        IEnumerable<IOnlineChatProvider> providers, OnlineAccess access, OnlineSpending spending, WebKey webKey,
        HttpContext context)
    {
        // Only FoxMem's own web app holds the web key, and it asks the user first. A process with just the API key
        // could forge a header, but it cannot know this per-run secret, so it cannot spend the user's money unnoticed.
        if (!webKey.Matches(context) || model.Name.Length == 0 ||
            providers.FirstOrDefault(p => p.Provider.Id == model.Provider) is not { } provider ||
            !access.IsReady(provider.Provider))
        {
            await WriteErrorAsync(context, 403, "This online model is not available.");

            return null;
        }

        // A damaged file hides the real total, so ask before spending more. Reservations count, so chats sent
        // together cannot all pass. Without a budget, nothing is refused.
        var overBudget = access.Limits.MonthlyBudget is { } cap && (spending.IsDamaged || spending.Committed >= cap);
        if (overBudget && !string.Equals(
            context.Request.Headers["X-FoxMem-Over-Budget"].ToString(), "true", StringComparison.OrdinalIgnoreCase))
        {
            await WriteErrorAsync(context, 428, "This month's budget for online models is used up.",
                "online_budget_reached");

            return null;
        }

        return provider;
    }

    /// <summary>Returns false after sending an error, if not even the last message fits.</summary>
    private static async Task<bool> ReportOmittedAsync(HttpContext context, int? omitted)
    {
        if (omitted is null)
        {
            await WriteErrorAsync(context, 413, "The last message is too long for the model's context size.");

            return false;
        }

        if (omitted > 0)
        {
            context.Response.Headers["X-FoxMem-Omitted-Messages"] =
                omitted.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return true;
    }

    private static string? GetString(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static string ExtractText(JsonNode? content)
    {
        if (GetString(content) is { } text)
        {
            return text;
        }

        if (content is JsonArray parts)
        {
            return string.Join(" ",
                parts.OfType<JsonObject>()
                    .Where(part => GetString(part["type"]) == "text")
                    .Select(part => GetString(part["text"]))
                    .OfType<string>());
        }

        return string.Empty;
    }

    private static async Task<bool> ForwardAsync(
        HttpContext context,
        Func<CancellationToken, Task<HttpResponseMessage>> send)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

        timeout.CancelAfter(TimeSpan.FromMinutes(10));

        var ct = timeout.Token;

        try
        {
            using var response = await send(ct);

            context.Response.StatusCode = (int)response.StatusCode;

            context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";

            context.Response.Headers.CacheControl = "no-store";

            context.Features
                .Get<IHttpResponseBodyFeature>()
                ?.DisableBuffering();

            await using var stream = await response.Content.ReadAsStreamAsync(ct);


            var buffer = new byte[8192];

            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(), ct);

                if (bytesRead == 0)
                {
                    break;
                }

                await context.Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead), ct);

                await context.Response.Body.FlushAsync(ct);

            }

            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            // The client disconnected.
        }
        catch (OperationCanceledException)
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                await WriteErrorAsync(context, 504, "LLM provider timed out.");
            }
        }
        catch (Exception ex)
            when (ex is HttpRequestException or IOException)
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                await WriteErrorAsync(context, 502, "LLM provider is unavailable.");
            }
        }

        return false;
    }

    internal static Task WriteErrorAsync(HttpContext context, int statusCode, string message,
        string type = "foxmem_gateway_error")
    {
        context.Response.StatusCode = statusCode;

        return context.Response.WriteAsJsonAsync(
            new
            {
                error = new
                {
                    message,
                    type
                }
            },
            cancellationToken: context.RequestAborted);
    }
}
