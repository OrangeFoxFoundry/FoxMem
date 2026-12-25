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

    public string ApiKey => _server.ApiKey;
    public string? Active => _server.Running ? _model : null;

    public async Task<ModelStatus> StatusAsync(ModelDownloads downloads, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return new ModelStatus(_library.List(), Active, _library.Options, downloads.List(),
                _library.DiskFree, _server.WorkingSet);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ModelRuntime(ModelLibrary library, string executable)
    {
        _library = library;
        _server = new LlamaServer(executable);
    }

    public Task<string[]> DevicesAsync(CancellationToken ct) => _server.DevicesAsync(ct);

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
                if (id != Active || _loaded?.GpuLayers != options.GpuLayers || _loaded.ContextSize != options.ContextSize)
                {
                    RequireIdle();
                    var path = _library.Resolve(id);
                    Stop();
                    try
                    {
                        await _server.StartAsync(path, id, options, ct);
                        _loaded = options;
                        _unloaded = false;
                        _model = id;
                    }
                    catch
                    {
                        Stop();
                        throw;
                    }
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
