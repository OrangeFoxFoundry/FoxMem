using System.Text;

namespace FoxMem.ModelManagement;

/// <summary>
/// Saves what llama-server prints while a model loads and works out why a load failed. Disposing it closes the
/// file. Later output is read and discarded, because it can include text from conversations.
/// </summary>
internal sealed class ServerLog : IDisposable
{
    public const string FileName = "chat-server.log";
    public const string PreviousFileName = "chat-server.previous.log";
    private const int MaximumLineLength = 4096;
    private const string LoadError = "error loading model: ";

    // The first entry found anywhere in the output wins, so specific causes come before general ones.
    private static readonly (string Text, string Reason)[] KnownErrors =
    [
        ("couldn't bind", Port),
        ("error: invalid argument", Setting),
        ("error while handling argument", Setting),
        ("unknown model architecture", Unsupported),
        ("unknown pre-tokenizer", Unsupported),
        ("unable to allocate", Memory),
        ("failed to allocate", Memory),
        ("out of memory", Memory),
        ("OutOfDeviceMemory", Memory),
        ("gguf_init_from", Damaged),
        ("not within the file bounds", Damaged),
        ("key not found in model", Damaged)
    ];

    private const string Port = "Port 8080 is in use. Close the other program and try again.";
    private const string Setting = "llama-server rejected a startup setting. Update it or check its environment variables.";
    private const string Unsupported =
        "This version of llama-server does not support the model. Update llama-server or choose another model.";
    private const string Memory =
        "Not enough memory. Reduce the context size or GPU layers, or choose a smaller model.";
    private const string Damaged = "The model file is damaged or incomplete. Download it again or choose another file.";

    private readonly Lock _sync = new();
    private readonly string _folder;
    private readonly string _apiKey;
    private readonly int _maximumBytes;
    private FileStream? _file;
    private bool _closed;
    private int _known = KnownErrors.Length;
    private string? _other;

    public ServerLog(string folder, string apiKey, int maximumBytes = 1_000_000)
    {
        _folder = folder;
        _apiKey = apiKey;
        _maximumBytes = maximumBytes;
        TryWrite(OpenNext);
    }

    /// <summary>A short explanation without local paths, or null if the output did not give one.</summary>
    public string? Reason
    {
        get
        {
            lock (_sync)
            {
                return _known < KnownErrors.Length ? KnownErrors[_known].Reason : _other;
            }
        }
    }

    /// <summary>Reads until the server closes its output. A full pipe would otherwise block the server.</summary>
    public async Task CopyAsync(TextReader source)
    {
        try
        {
            using (source)
            {
                while (await source.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    Add(line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The server has gone.
        }
    }

    private void Add(string line)
    {
        lock (_sync)
        {
            // llama-server prints the end of its key, so replacing the whole key is not enough.
            if (_closed || line.Contains("api_key", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("api-key", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            line = line.Replace(_apiKey, "[removed]", StringComparison.OrdinalIgnoreCase);
            if (line.Length > MaximumLineLength)
            {
                line = line[..MaximumLineLength];
            }

            FindReason(line);
            TryWrite(() => Write(line));
        }
    }

    private void FindReason(string line)
    {
        var known = Array.FindIndex(KnownErrors, e => line.Contains(e.Text, StringComparison.OrdinalIgnoreCase));
        if (known >= 0)
        {
            _known = Math.Min(_known, known);
        }

        var start = line.IndexOf(LoadError, StringComparison.Ordinal);
        if (start >= 0)
        {
            var text = line[(start + LoadError.Length)..].Trim().TrimEnd('.');
            if (text.Length is > 0 and <= 200 && text.IndexOfAny(['/', '\\']) < 0)
            {
                _other = $"llama-server could not load the model: {text}.";
            }
        }
    }

    private void Write(string line)
    {
        if (_file == null)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        if (_file.Length + bytes.Length > _maximumBytes)
        {
            // Failures are explained at the end, so keep the newest output.
            OpenNext();
        }

        _file.Write(bytes);
    }

    private void OpenNext()
    {
        _file?.Dispose();
        _file = null;
        var path = Path.Combine(_folder, FileName);
        if (File.Exists(path))
        {
            File.Move(path, Path.Combine(_folder, PreviousFileName), true);
        }

        // Unbuffered, so the last lines survive a crash.
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            BufferSize = 0
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        _file = new FileStream(path, options);
    }

    /// <summary>A log that cannot be written must not stop a model loading.</summary>
    private void TryWrite(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _closed = true;
            _file?.Dispose();
            _file = null;
        }
    }
}
