using System.Text.Json;
using FoxMem.ModelManagement;
using FoxMem.Web.Services;

namespace FoxMem.Web.Components.Pages;

public partial class Setup : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private ModelStatus? _state;
    private HardwareInfo? _hardware;
    private string? _error;
    private bool _busy = true;
    private bool _watching;
    private bool HasModel => _state?.Library.Any(m => m.Available) == true;
    private bool Downloading => _state?.Downloads.Any(d => d.Running) == true;

    protected override async Task OnInitializedAsync()
    {
        var token = _stop.Token;
        await UpdateAsync(CheckHardwareAsync);
        _ = PollAsync(token);
    }

    private Task RefreshAsync() => UpdateAsync(_hardware == null ? CheckHardwareAsync : _ => Task.CompletedTask);

    private Task RunAsync(ModelAction action, string id) => UpdateAsync(ct => Api.RunAsync(action, id, ct));

    private async Task CheckHardwareAsync(CancellationToken ct)
    {
        if (await Api.GetAsync(ct) is not { } state || state.Library.Any(m => m.Available))
        {
            return;
        }

        try
        {
            _hardware = await Api.HardwareAsync(ct);
        }
        catch (Exception ex) when (IsExpected(ex) && !ct.IsCancellationRequested)
        {
            // This only drives the recommendation, so the models are still offered without it.
        }
    }

    private async Task UpdateAsync(Func<CancellationToken, Task> action)
    {
        _busy = true;
        _error = null;
        var ct = _stop.Token;
        try
        {
            try
            {
                await action(ct);
            }
            catch (InvalidDataException ex)
            {
                _error = ex.Message;
            }
            Show(await Api.GetAsync(ct));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _error = "Could not reach FoxMem. Check that it is running, then refresh.";
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (_busy || !Downloading)
                {
                    continue;
                }

                var current = _state;
                try
                {
                    var next = await Api.GetAsync(ct);
                    if (!_busy && _state == current)
                    {
                        _error = null;
                        Show(next);
                    }
                }
                catch (Exception ex) when (IsExpected(ex) && !ct.IsCancellationRequested)
                {
                    _error = "Lost contact with FoxMem. Trying again…";
                }
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void Show(ModelStatus? state)
    {
        _state = state;
        // Only move on for a download seen here, so opening this page later does not redirect.
        if (_watching && HasModel)
        {
            Navigation.NavigateTo("/chat");
        }
        _watching = Downloading;
    }

    private ModelDownload? Suggested(ModelStatus state) => _hardware?.Suggest(
        ModelCatalogue.Models.Where(m => m.Bytes - Downloaded(state, m) <= state.DiskFree), state.Options.ContextSize);

    /// <summary>Puts a download that has started first, then the suggestion.</summary>
    private ModelDownload? Featured(ModelStatus state) =>
        ModelCatalogue.Models.Where(m => Downloaded(state, m) > 0 || IsRunning(state, m))
            .MaxBy(m => IsRunning(state, m)) ?? Suggested(state);

    private static long Downloaded(ModelStatus state, ModelDownload model) =>
        state.Downloads.Single(d => d.FileName == model.FileName).Bytes;

    private static bool IsRunning(ModelStatus state, ModelDownload model) =>
        state.Downloads.Single(d => d.FileName == model.FileName).Running;

    private static bool IsExpected(Exception ex) =>
        ex is HttpRequestException or JsonException or OperationCanceledException;

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
