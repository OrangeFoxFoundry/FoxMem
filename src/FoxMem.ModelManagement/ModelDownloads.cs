namespace FoxMem.ModelManagement;

public sealed record DownloadState(string FileName, long Bytes, bool Running, string? Error);

public sealed class ModelDownloads : IDisposable
{
    private readonly ModelLibrary _library;
    private readonly HttpClient _client;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, string> _errors = [];
    private CancellationTokenSource? _stop;
    private string? _current;
    private Task _task = Task.CompletedTask;

    public ModelDownloads(ModelLibrary library, HttpClient client)
    {
        _library = library;
        _client = client;
    }

    private string Partial(string name) => Path.Combine(_library.DownloadFolder, name + ".part");

    public DownloadState[] List()
    {
        lock (_sync)
        {
            return ModelCatalogue.Models.Select(model =>
            {
                var file = new FileInfo(Partial(model.FileName));
                return new DownloadState(model.FileName, file.Exists ? file.Length : 0,
                    _current == model.FileName, _errors.GetValueOrDefault(model.FileName));
            }).ToArray();
        }
    }

    public void SetFolder(string? path)
    {
        lock (_sync)
        {
            // Partial files stay in the folder they started in, so moving on would strand them.
            if (_current != null || ModelCatalogue.Models.Any(m => File.Exists(Partial(m.FileName))))
            {
                throw new InvalidDataException("Finish or cancel your downloads before changing the folder.");
            }

            _library.SetDownloadFolder(path);
        }
    }

    public void Start(string name)
    {
        var model = ModelCatalogue.Models.SingleOrDefault(m => m.FileName == name)
            ?? throw new InvalidDataException("Select a model from the catalogue.");
        lock (_sync)
        {
            if (_current != null || _library.List().Any(m => m.FileName == name))
            {
                throw new InvalidDataException("Finish the current download or choose a model you do not have.");
            }

            if (File.Exists(Path.Combine(_library.DownloadFolder, name)))
            {
                throw new InvalidDataException("The download folder already has this file. Import it instead.");
            }

            var partial = new FileInfo(Partial(name));
            var remaining = model.Bytes - (partial.Exists ? partial.Length : 0);
            if (remaining > _library.DiskFree)
            {
                throw new InvalidDataException("There is not enough free disk space.");
            }

            Directory.CreateDirectory(_library.DownloadFolder);
            _current = name;
            _errors.Remove(name);
            _stop = new CancellationTokenSource();
            _task = DownloadAsync(model, _stop.Token);
        }
    }

    private async Task DownloadAsync(ModelDownload model, CancellationToken token)
    {
        var name = model.FileName;
        string? error = null;
        try
        {
            await ModelTransfer.FetchAsync(_client, model.File, Partial(name), token);
            lock (_sync)
            {
                if (!token.IsCancellationRequested)
                {
                    _library.Install(name, Partial(name));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (Exception) { error = "Download interrupted. Check your connection and disk space, then resume."; }
        finally
        {
            lock (_sync)
            {
                if (error != null)
                {
                    _errors[name] = error;
                }
                _current = null;
                _stop!.Dispose();
                _stop = null;
            }
        }
    }

    public async Task StopAsync(string name, bool discard)
    {
        if (!ModelCatalogue.Models.Any(m => m.FileName == name))
        {
            throw new InvalidDataException("Unknown download.");
        }

        Task task;
        lock (_sync)
        {
            if (_current != name)
            {
                if (discard)
                {
                    Discard(name);
                }
                return;
            }

            task = _task;
            _stop!.Cancel();
        }

        await task;
        lock (_sync)
        {
            if (discard && _current != name)
            {
                Discard(name);
            }
        }
    }

    private void Discard(string name)
    {
        File.Delete(Partial(name));
        _errors.Remove(name);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _stop?.Cancel();
        }
        _client.Dispose();
    }
}
