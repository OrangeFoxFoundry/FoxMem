namespace FoxMem.ModelManagement;

public sealed class ModelRuntime : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LlamaServer _server;
    private readonly ModelLibrary _library;
    private string? _model;
    private int _requests;
    private ModelOptions? _loaded;
    private bool _unloaded;
    private volatile ModelLoad? _loading;
    private string? _loadError;

    public string ApiKey => _server.ApiKey;
    public string? Active => _server.Running ? _model : null;

    public ModelStatus Status(ModelDownloads downloads)
    {
        var models = _library.List();
        var transfers = downloads.List();
        var free = _library.DiskFree;
        if (!_gate.Wait(0))
        {
            return new ModelStatus(models, null, _library.Options, transfers, free, 0, true, _loading, null,
                _library.DownloadFolder);
        }

        try
        {
            return new ModelStatus(models, Active, _library.Options, transfers, free, _server.WorkingSet,
                false, null, _loadError, _library.DownloadFolder);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ModelRuntime(ModelLibrary library, string executable)
    {
        _library = library;
        _server = new LlamaServer(executable, library.Folder);
    }

    public async Task<HardwareInfo> HardwareAsync(CancellationToken ct) =>
        new(await _server.DevicesAsync(ct), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public async Task<IDisposable> AcquireAsync(string? id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (id == null && Active == null)
            {
                if (!_unloaded)
                {
                    id = _library.List().FirstOrDefault(m => m.Available)?.Id;
                }
                if (id == null)
                {
                    throw new HttpRequestException("No chat model loaded.");
                }
            }
            if (id != null)
            {
                var options = _library.Options;
                if (id != Active || _loaded == null || _loaded.GpuLayers != options.GpuLayers ||
                    _loaded.ContextSize != options.ContextSize)
                {
                    RequireIdle();
                    await LoadAsync(id, options, ct);
                }
            }

            Interlocked.Increment(ref _requests);
            return new Lease(this);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Uses the model that is already loaded. Returns null instead of loading one or waiting for it.</summary>
    public async Task<IDisposable?> TryAcquireLoadedAsync(CancellationToken ct)
    {
        // A load holds the gate for up to a few minutes, but everything else releases it quickly.
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(1), ct))
        {
            return null;
        }

        try
        {
            if (Active == null)
            {
                return null;
            }

            Interlocked.Increment(ref _requests);
            return new Lease(this);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LoadAsync(string id, ModelOptions options, CancellationToken ct)
    {
        var path = _library.Resolve(id);
        _loading = new ModelLoad(id, DateTimeOffset.UtcNow);
        _loadError = null;
        try
        {
            Stop();
            await _server.StartAsync(path, id, options, ct);
            _loaded = options;
            _unloaded = false;
            _model = id;
        }
        catch (Exception ex)
        {
            _loadError = ex switch
            {
                OperationCanceledException when ct.IsCancellationRequested => null,
                OperationCanceledException => "Loading timed out. Try a smaller model or reduce the context size.",
                InvalidDataException => ex.Message,
                _ => "Could not start the chat server. Check the model file and llama-server settings."
            };
            Stop();
            throw;
        }
        finally
        {
            _loading = null;
        }
    }

    private sealed class Lease(ModelRuntime owner) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref owner._requests);
    }

    private void RequireIdle()
    {
        if (_requests != 0)
        {
            throw new InvalidDataException("The model is busy. Wait for the current request to finish.");
        }
    }

    private void Stop()
    {
        _model = null;
        _server.Stop();
    }

    public async Task UnloadAsync(string id, bool remove, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (remove)
            {
                if (id == Active)
                {
                    throw new InvalidDataException("Unload this model before removing it.");
                }
                _library.Remove(id);
            }
            else if (id == Active)
            {
                RequireIdle();
                _unloaded = true;
                Stop();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _server.Dispose();
}
