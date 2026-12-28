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
        group.MapGet("/models", GetModelsAsync);
        group.MapGet("/send-limit", (OnlineAccess access) => new OnlineSendLimit(access.SendLimit));
        group.MapPut("/send-limit", ChangeSendLimit);
    }

    private static IEnumerable<OnlineProviderStatus> List(IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access) => providers.Select(p => new OnlineProviderStatus(
            p.Provider.Id, p.Provider.Name, access.GetKey(p.Provider) is not null, access.IsOn(p.Provider)));

    private static IResult Change(string id, OnlineSwitch request, IEnumerable<IOnlineChatProvider> providers,
        OnlineAccess access)
    {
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

    private static IResult ChangeSendLimit(OnlineSendLimit request, OnlineAccess access) =>
        OnlineSendLimit.Choices.Contains(request.Tokens)
            ? Save(() => access.SetSendLimit(request.Tokens))
            : Results.Problem("Choose one of the listed limits.", statusCode: 422);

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
                    .Select(m => new OnlineModelName(new OnlineModel(provider.Provider.Id, m.Id).ToString(), m.Name)));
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
