using System.Net;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace FoxMem.ModelManagement;

internal sealed class LlamaServer : IDisposable
{
    private readonly string _executable;
    private readonly string _logFolder;
    private readonly HttpClient _client;
    private Process? _process;
    private ServerLog? _log;

    public string ApiKey { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public bool Running => _process is { HasExited: false };
    public long WorkingSet
    {
        get
        {
            if (!Running)
            {
                return 0;
            }

            _process!.Refresh();
            return _process.WorkingSet64;
        }
    }

    public LlamaServer(string executable, string logFolder)
    {
        _executable = Path.GetFullPath(executable);
        _logFolder = logFolder;
        _client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("http://127.0.0.1:8080/v1/"),
            Timeout = TimeSpan.FromSeconds(3)
        };
        _client.DefaultRequestHeaders.Authorization = new("Bearer", ApiKey);
    }

    internal ProcessStartInfo CreateStartInfo()
    {
        var info = new ProcessStartInfo(_executable)
        {
            WorkingDirectory = Path.GetDirectoryName(_executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var key in info.Environment.Keys.Where(IsAppSetting).ToArray())
        {
            info.Environment.Remove(key);
        }
        // Memory-mapped loading slows to a crawl on hard disks once a large model fills the free RAM.
        // Older builds ignore an unknown variable but reject an unknown argument.
        info.Environment.TryAdd("LLAMA_ARG_LOAD_MODE", "none");
        return info;
    }

    public async Task<string[]> DevicesAsync(CancellationToken ct)
    {
        var info = CreateStartInfo();
        info.ArgumentList.Add("--list-devices");
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var process = Process.Start(info)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (await output + "\n" + await errors).Split('\n', StringSplitOptions.TrimEntries)
                .Where(line => line.Contains("MiB free") && line.Contains('('))
                .Distinct().ToArray();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    public async Task StartAsync(string path, string id, ModelOptions options, CancellationToken ct)
    {
        var info = CreateStartInfo();
        string[] arguments =
        [
            "--model", path, "--alias", id, "--host", "127.0.0.1", "--port", "8080", "--parallel", "1",
            "--ctx-size", options.ContextSize.ToString(CultureInfo.InvariantCulture),
            "--n-gpu-layers", options.GpuLayers.ToString(CultureInfo.InvariantCulture)
        ];
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        info.Environment["LLAMA_API_KEY"] = ApiKey;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;

        _process = Process.Start(info)!;
        var log = _log = new ServerLog(_logFolder, ApiKey);
        var output = Task.WhenAll(log.CopyAsync(_process.StandardOutput), log.CopyAsync(_process.StandardError));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        while (Running)
        {
            await Task.Delay(350, timeout.Token);
            if (!Running)
            {
                // Another server on this port could answer the checks below and hide the reason.
                break;
            }
            try
            {
                using var health = await _client.GetAsync("/health", timeout.Token);
                if (!Ready(health))
                {
                    continue;
                }

                using var response = await _client.GetAsync("models", timeout.Token);
                if (!Ready(response))
                {
                    continue;
                }

                var models = await response.Content.ReadFromJsonAsync<ModelList>(timeout.Token);
                if (models?.Data?.Any(m => m.Id == id) != true)
                {
                    throw new InvalidDataException("llama-server reported a different model. Check the alias and port 8080.");
                }
                if (Running)
                {
                    // Close the log before any conversation reaches the server.
                    log.Dispose();
                    return;
                }
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!timeout.IsCancellationRequested) { }
        }

        // Let the last lines arrive. A child process could hold the output open, so do not wait for long.
        await Task.WhenAny(output, Task.Delay(TimeSpan.FromSeconds(2), ct));
        var reason = log.Reason ??
            $"llama-server exited with code {_process.ExitCode}. Check model compatibility and available memory.";
        throw new InvalidDataException($"{reason} See {ServerLog.FileName} for details.");
    }

    internal static bool Ready(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return false;
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidDataException($"llama-server returned HTTP {(int)response.StatusCode} during startup. " +
                "Check the server configuration and port 8080.");
        }

        return true;
    }

    private sealed record ModelList(Model[] Data);
    private sealed record Model(string Id);

    private static bool IsAppSetting(string key) =>
        key.StartsWith("FoxMem", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("Engram", StringComparison.OrdinalIgnoreCase);

    public void Stop()
    {
        _log?.Dispose();
        _log = null;
        if (Running)
        {
            _process!.Kill(entireProcessTree: true);
            if (!_process.WaitForExit(5000))
            {
                throw new TimeoutException("llama-server did not stop.");
            }
        }
        _process?.Dispose();
        _process = null;
    }

    public void Dispose()
    {
        Stop();
        _client.Dispose();
    }
}
