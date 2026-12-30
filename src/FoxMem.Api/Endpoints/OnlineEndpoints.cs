using FoxMem.Api.Security;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;

namespace FoxMem.Api.Endpoints;

/// <summary>Switches for online models. Keys are entered in the launcher, and no route accepts or returns one.</summary>
public static class OnlineEndpoints
{
    public static void MapOnlineEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/online");
        group.MapGet("", List);
        group.MapPut("/{id}", Change);
        group.MapPut("/{id}/memories", ChangeMemories);
        group.MapGet("/models", GetModelsAsync);
        group.MapGet("/limits", (OnlineAccess access, OnlineSpending spending,
            IEnumerable<IOnlineChatProvider> providers) => new OnlineLimitStatus(access.Limits, spending.ThisMonth,
                [.. providers.Where(p => access.AlwaysSendsMemories(p.Provider)).Select(p => p.Provider.Id)]));
        group.MapPut("/limits", (OnlineLimits limits, OnlineAccess access, WebKey webKey, HttpContext context) =>
            !webKey.Matches(context) ? Forbid()
            : limits.IsValid
                ? Save(() => access.SetLimits(limits))
                : Results.Problem($"Choose a budget from $1 to ${OnlineLimits.MaxBudget:N0}, and one of the listed limits.",
                    statusCode: 422));
    }

    // Only FoxMem's own web app may turn a provider on or change the budget, so a process with just the API key cannot.
    private static IResult Forbid() => Results.StatusCode(StatusCodes.Status403Forbidden);

    private static IEnumerable<OnlineProviderStatus> List(IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access) => providers.Select(p => new OnlineProviderStatus(
            p.Provider.Id, p.Provider.Name, access.GetKey(p.Provider) is not null, access.IsOn(p.Provider),
            access.AlwaysSendsMemories(p.Provider)));

    private static IResult Change(string id, OnlineSwitch request, IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access, WebKey webKey, HttpContext context)
    {
        if (!webKey.Matches(context))
        {
            return Forbid();
        }

        if (providers.FirstOrDefault(p => p.Provider.Id == id)?.Provider is not { } provider)
        {
            return Results.NotFound();
        }

        if (request.On && access.GetKey(provider) is null)
        {
            return Results.Problem($"Add your {provider.Name} API key in the FoxMem launcher first.", statusCode: 422);
        }

        return Save(() => access.SetOn(provider, request.On));
    }

    /// <summary>Changes whether every chat with this provider sends memories without asking.</summary>
    private static IResult ChangeMemories(string id, OnlineSwitch request, IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access, WebKey webKey, HttpContext context)
    {
        if (!webKey.Matches(context))
        {
            return Forbid();
        }

        if (providers.FirstOrDefault(p => p.Provider.Id == id)?.Provider is not { } provider)
        {
            return Results.NotFound();
        }

        if (request.On && !access.IsOn(provider))
        {
            return Results.Problem($"Allow {provider.Name} models in chat first.", statusCode: 422);
        }

        return Save(() => access.SetAlwaysSendsMemories(provider, request.On));
    }

    private static IResult Save(Action change)
    {
        try
        {
            change();
            return Results.NoContent();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Results.Problem("FoxMem could not save this setting.", statusCode: 500);
        }
    }

    private static async Task<OnlineModelList> GetModelsAsync(IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access, CancellationToken cancellationToken)
    {
        var models = new List<OnlineModelName>();
        var failed = new List<string>();
        foreach (var provider in providers.Where(p => access.IsReady(p.Provider)))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                models.AddRange((await provider.GetModelsAsync(timeout.Token))
                    .Select(m => m with { Id = new OnlineModel(provider.Provider.Id, m.Id).ToString() }));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                or System.Text.Json.JsonException ||
                (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                failed.Add(provider.Provider.Name);
            }
        }

        return new OnlineModelList(models, failed);
    }

    /// <summary>Failed names the providers whose models could not be listed.</summary>
    private sealed record OnlineModelList(IReadOnlyList<OnlineModelName> Models, IReadOnlyList<string> Failed);
}
