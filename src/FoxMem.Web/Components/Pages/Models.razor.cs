using System.Text.Json;
using FoxMem.ModelManagement;
using FoxMem.Web.Services;

namespace FoxMem.Web.Components.Pages;

public partial class Models : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private ModelStatus? _state;
    private HardwareInfo? _hardware;
    private ModelLoad? _pending;
    private ModelLoad? Loading => _state?.Loading ?? _pending;
    private string? _busy;
    private string? _error;
    private string? _confirm;
    private string _path = "";
    private string _filter = "";
    private bool _discover;
    private bool _pollFailed;
    private bool Busy => _busy != null;
    private bool CanPoll => (!Busy || _pending != null) && !_pollFailed;
    private bool Downloading => _state?.Downloads.Any(d => d.Running) == true;

    protected override async Task OnInitializedAsync()
    {
        var token = _stop.Token;
        await RefreshAsync();
        _discover = _state?.Library.Length == 0;
        _ = PollAsync(token);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (CanPoll && (Downloading || _state?.Changing == true || Loading != null))
                {
                    var current = _state;
                    ModelStatus? next;
                    try
                    {
                        next = await Api.GetAsync(ct);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                    {
                        _pollFailed = true;
                        _error = "Lost contact with FoxMem. Refresh to check download progress.";
                        StateHasChanged();
                        continue;
                    }
                    if (CanPoll && _state == current)
                    {
                        _state = next;
                        StateHasChanged();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private Task RefreshAsync() => UpdateAsync("Refreshing", _ => Task.CompletedTask);

    private async Task UpdateAsync(string label, Func<CancellationToken, Task> action)
    {
        if (Busy)
        {
            return;
        }

        _busy = label;
        _confirm = null;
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
            _state = await Api.GetAsync(ct);
            _pollFailed = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _error = "Could not reach the model service. Check FoxMem and refresh.";
        }
        finally
        {
            _busy = null;
            _pending = null;
        }
    }

    private Task RunAsync(ModelAction action, string id) =>
        UpdateAsync($"{action} · {id}", ct =>
        {
            if (action == ModelAction.Load)
            {
                _pending = new ModelLoad(id, DateTimeOffset.UtcNow);
            }
            return Api.RunAsync(action, id, ct);
        });

    private Task SetDefaultAsync(string? id) =>
        UpdateAsync("Saving default model", ct => Api.UpdateOptionsAsync(o => o with { DefaultModel = id }, ct));

    private Task HardwareAsync() => UpdateAsync("Checking hardware", async ct =>
    {
        _hardware = await Api.HardwareAsync(ct);
        _discover = true;
    });

    private Task ImportAsync() => UpdateAsync("Importing model", async ct =>
    {
        await Api.ImportAsync(_path.Trim().Trim('"'), ct);
        _path = "";
        _discover = false;
    });

    internal static (string Label, string Style) Describe(ModelFit fit) => fit switch
    {
        ModelFit.Gpu => ("Fits your GPU", "model-note"),
        ModelFit.Slower => ("Will run slower", "muted"),
        _ => ("Too large", "model-danger")
    };

    private static string Describe(HardwareInfo hardware)
    {
        var gpus = hardware.Gpus.Select(gpu => $"{gpu.Name} ({(gpu.Shared ? "shares system RAM" : Memory(gpu.Bytes))})");
        return string.Join(" · ", [.. gpus.DefaultIfEmpty("llama-server found no GPU"), $"{Memory(hardware.Ram)} RAM"]);
    }

    // Memory is sold in binary gigabytes, unlike the file sizes below.
    private static string Memory(long bytes) => $"{bytes / (double)(1L << 30):0} GB";

    internal static string Size(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1e9:0.00} GB" : $"{bytes / 1e6:0.#} MB";

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
