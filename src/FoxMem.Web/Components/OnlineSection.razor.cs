using System.Text.Json;
using FoxMem.Core.Models;
using Microsoft.AspNetCore.Components;

namespace FoxMem.Web.Components;

public partial class OnlineSection : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private OnlineProviderStatus[] _providers = [];
    private OnlineLimitStatus? _status;
    private decimal? _budget;
    private bool _busy;
    private string? _error;

    protected override Task OnInitializedAsync() => RefreshAsync();

    private Task RefreshAsync() => RunAsync(_ => Task.CompletedTask);

    private Task SetAsync(OnlineProviderStatus provider) => RunAsync(ct => Api.SetAsync(provider.Id, !provider.On, ct));

    private Task SetSendTokensAsync(ChangeEventArgs change) => int.TryParse(change.Value?.ToString(), out var tokens)
        ? SetLimitsAsync(limits => limits with { SendTokens = tokens }) : Task.CompletedTask;

    private Task SetLongChatsAsync(ChangeEventArgs change) =>
        Enum.TryParse<LongChatMode>(change.Value?.ToString(), out var mode)
            ? SetLimitsAsync(limits => limits with { LongChats = mode }) : Task.CompletedTask;

    private Task SetBudgetAsync() => SetLimitsAsync(limits => limits with { MonthlyBudget = _budget });

    private Task SetReuseAsync() => SetLimitsAsync(limits => limits with { ReuseMessages = !limits.ReuseMessages });

    // Start from what is saved now, in case another tab changed a different setting.
    private Task SetLimitsAsync(Func<OnlineLimits, OnlineLimits> change) => RunAsync(async ct =>
        await Api.SetLimitsAsync(change((await Api.GetLimitsAsync(ct)).Limits), ct));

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
            _status = await Api.GetLimitsAsync(_stop.Token);
            _budget = _status.Limits.MonthlyBudget;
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
