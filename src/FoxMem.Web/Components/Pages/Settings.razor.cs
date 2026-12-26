using System.Text.Json;
using FoxMem.ModelManagement;

namespace FoxMem.Web.Components.Pages;

public partial class Settings : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private ModelStatus? _state;
    private string? _busy;
    private string? _saved;
    private string? _error;
    private string _folder = "";
    private int _context;
    private int? _layers;
    private bool Busy => _busy != null;

    protected override Task OnInitializedAsync() => RefreshAsync();

    private Task RefreshAsync() => UpdateAsync("Loading settings…", null, async ct =>
    {
        _state = await Api.GetAsync(ct);
        ShowServer();
        ShowFolder();
    });

    private Task SaveServerAsync() => UpdateAsync("Saving chat server settings…", "Chat server settings saved.", async ct =>
    {
        await Api.UpdateOptionsAsync(o => o with { ContextSize = _context, GpuLayers = _layers }, ct);
        _state = await Api.GetAsync(ct);
        ShowServer();
    });

    private Task SetFolderAsync(string? path) => UpdateAsync("Saving download folder…", "Download folder saved.", async ct =>
    {
        await Api.SetFolderAsync(path?.Trim().Trim('"'), ct);
        _state = await Api.GetAsync(ct);
        ShowFolder();
    });

    // Each save refreshes only its own fields, so unsaved edits in the other group are kept.
    private void ShowServer()
    {
        if (_state is { } state)
        {
            _context = state.Options.ContextSize;
            _layers = state.Options.GpuLayers;
        }
    }

    private void ShowFolder() => _folder = _state?.DownloadFolder ?? "";

    private async Task UpdateAsync(string label, string? saved, Func<CancellationToken, Task> action)
    {
        if (Busy)
        {
            return;
        }

        _busy = label;
        _saved = null;
        _error = null;
        try
        {
            await action(_stop.Token);
            _saved = saved;
        }
        catch (InvalidDataException ex)
        {
            _error = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _error = "Could not reach the model service. Check FoxMem and refresh.";
        }
        finally
        {
            _busy = null;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
