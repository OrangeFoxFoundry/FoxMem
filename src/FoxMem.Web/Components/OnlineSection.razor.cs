using System.Text.Json;
using FoxMem.Core.Models;
using Microsoft.AspNetCore.Components;

namespace FoxMem.Web.Components;

public partial class OnlineSection : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private OnlineProviderStatus[] _providers = [];
    private int _sendLimit = OnlineSendLimit.Default;
    private bool _busy;
    private string? _error;

    protected override Task OnInitializedAsync() => RefreshAsync();

    private Task RefreshAsync() => RunAsync(_ => Task.CompletedTask);

    private Task SetAsync(OnlineProviderStatus provider) => RunAsync(ct => Api.SetAsync(provider.Id, !provider.On, ct));

    private Task SetSendLimitAsync(ChangeEventArgs change) => RunAsync(ct =>
        int.TryParse(change.Value?.ToString(), out var tokens) ? Api.SetSendLimitAsync(tokens, ct) : Task.CompletedTask);

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _error = null;
        try
        {
            try
            {
                await action(_stop.Token);
            }
            catch (InvalidDataException ex)
            {
                _error = ex.Message;
            }

            // Show what is really saved, even if the change failed.
            _providers = await Api.GetAsync(_stop.Token);
            _sendLimit = await Api.GetSendLimitAsync(_stop.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _error = "Could not check the online model settings. Check that FoxMem is running, then try again.";
        }
        finally
        {
            _busy = false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
