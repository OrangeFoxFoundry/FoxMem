using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Security.Cryptography;

namespace FoxMem.Launcher;

internal sealed class LocalServices : IDisposable
{
    public const string Home = "http://127.0.0.1:5001/";
    private const string Api = "http://127.0.0.1:5000/";
    private readonly List<Process> _processes = [];
    private readonly List<Task> _logs = [];
    private readonly ProcessJob? _job = OperatingSystem.IsWindows() ? new() : null;
    private readonly HttpClient _client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    })
    { Timeout = TimeSpan.FromSeconds(5) };

    private string _launcherKey = "";
    private string _embeddingKey = "";

    public string? LogFolder { get; private set; }
    public bool HasExited => _processes.Any(process => process.HasExited);

    public async Task StartAsync(LauncherSettings settings, string key, Action<string> status,
        CancellationToken token, string? testFolder = null)
    {
        var models = settings.StartModels;
        var ports = models ? new[] { 5000, 5001, 8080, 8081 } : [5000, 5001];
        foreach (var listener in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
        {
            if (ports.Contains(listener.Port))
            {
                throw new InvalidOperationException($"Port {listener.Port} is busy. Close the other service and retry.");
            }
        }

        LogFolder = ServiceLogs.CreateRun(testFolder ?? ServiceLogs.Root);
        if (models)
        {
            if (!File.Exists(settings.ServerPath) || !File.Exists(settings.EmbeddingsPath))
            {
                throw new InvalidOperationException("The files for chat are missing. Set up chat, or choose " +
                    $"{Executable("llama-server")} and the Nomic model.");
            }

            status("Loading Nomic...");
            // A key keeps other local programs off the embedding server, as the chat server on 8080 already has one.
            // It goes through the environment, not the command line, so it stays out of the process list and the logs.
            _embeddingKey = RandomNumberGenerator.GetHexString(64);
            var embeddingInfo = CreateStartInfo(settings.ServerPath);
            foreach (var argument in new[]
            {
                "--model", settings.EmbeddingsPath, "--alias", "nomic-embed-text-v1.5",
                "--host", "127.0.0.1", "--port", "8081", "--embedding", "--pooling", "mean", "--device", "none",
                "--n-gpu-layers", "0", "--ctx-size", "2048", "--batch-size", "2048", "--ubatch-size", "2048",
                "--parallel", "1", "--threads", "4"
            })
            {
                embeddingInfo.ArgumentList.Add(argument);
            }

            embeddingInfo.Environment["LLAMA_API_KEY"] = _embeddingKey;
            var embeddings = Start("nomic", embeddingInfo);
            await WaitAsync(embeddings, "Nomic", "http://127.0.0.1:8081/health", token, _embeddingKey);
        }

        status("Starting the memory service...");
        var api = CreateStartInfo(Path.Combine(AppContext.BaseDirectory, "Api", Executable("FoxMem.Api")));
        api.RedirectStandardInput = true;
        api.Environment["FOXMEM_DESKTOP_PIPE"] = "1";
        var env = api.Environment;
        env["FoxMem__ApiKey"] = key;
        // Shared with the web app alone, so the API can tell its requests from any other holder of the API key.
        var webKey = RandomNumberGenerator.GetHexString(64);
        env["FoxMem__WebKey"] = webKey;
        env["FoxMem__Provider__BaseUrl"] = "http://127.0.0.1:8080/v1/";
        env["FoxMem__Embeddings__BaseUrl"] = "http://127.0.0.1:8081/v1/";
        env["FoxMem__Embeddings__Model"] = "nomic-embed-text-v1.5";
        env["FoxMem__Embeddings__MinimumSimilarity"] = "0.55";
        env["FoxMem__Embeddings__Enabled"] = models.ToString();
        env["FoxMem__Reranking__Enabled"] = models.ToString();
        env["FoxMem__Reranking__Model"] = "engram-qwen";
        env["FoxMem__Resolution__Enabled"] = models.ToString();
        env["FoxMem__Resolution__Model"] = "engram-qwen";
        env["FoxMem__Learning__Enabled"] = (models && settings.Learn).ToString();
        if (models)
        {
            env["FoxMem__Embeddings__ApiKey"] = _embeddingKey;
            env["FoxMem__Models__Server"] = Path.GetFullPath(settings.ServerPath);
            env["FoxMem__Models__Chat"] = settings.Chat;
        }

        if (testFolder != null)
        {
            env["FoxMem__DatabasePath"] = Path.Combine(testFolder, "test.db");
            env["FoxMem__Online__Folder"] = Path.Combine(testFolder, "online");
        }

        token.ThrowIfCancellationRequested();
        var service = Start("api", api);
        await WaitAsync(service, "FoxMem API", Api + "health", token);
        foreach (var path in new[] { "api/memories", "api/memory-candidates?status=pending&limit=1" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
            request.Headers.Add("X-Api-Key", key);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
        }

        status("Opening FoxMem...");
        token.ThrowIfCancellationRequested();
        var web = CreateStartInfo(Path.Combine(AppContext.BaseDirectory, "Web", Executable("FoxMem.Web")));
        web.RedirectStandardInput = true;
        web.Environment["FOXMEM_DESKTOP_PIPE"] = "1";
        web.Environment["FoxMemWeb__ApiKey"] = key;
        web.Environment["FoxMemWeb__WebKey"] = webKey;
        _launcherKey = RandomNumberGenerator.GetHexString(64);
        web.Environment["FoxMemWeb__LauncherKey"] = _launcherKey;
        await WaitAsync(Start("web", web), "FoxMem Web", Home + "health", token);
    }

    /// <summary>Creates a link that signs one browser in. It works once and expires after five minutes.</summary>
    public async Task<string> CreateLinkAsync(string page, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Home + "sign-in/link?page=" + Uri.EscapeDataString(page));
        request.Headers.Add("X-FoxMem-Launcher-Key", _launcherKey);
        using var response = await _client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        // Escaping keeps the address on FoxMem even if another program has taken the port.
        return Home + "sign-in?token=" + Uri.EscapeDataString(await response.Content.ReadAsStringAsync(token));
    }

    public static string Executable(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static ProcessStartInfo CreateStartInfo(string path)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!
        };
        foreach (var variable in new[] { "FoxMem__ApiKey", "FoxMemWeb__ApiKey", "Engram__ApiKey", "EngramWeb__ApiKey" })
        {
            info.Environment.Remove(variable);
        }

        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["DOTNET_ENVIRONMENT"] = "Production";
        return info;
    }

    private Process Start(string name, string file, params string[] arguments)
    {
        var info = CreateStartInfo(file);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return Start(name, info);
    }

    private Process Start(string name, ProcessStartInfo info)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the local service.");
        _processes.Add(process);
        // Stop still ends the process if Windows refuses, so this only matters after a crash.
        _job?.TryAdd(process);
        var path = Path.Combine(LogFolder!, name);
        _logs.Add(ServiceLogs.CopyAsync(process.StandardOutput.BaseStream, path + ".stdout.log"));
        _logs.Add(ServiceLogs.CopyAsync(process.StandardError.BaseStream, path + ".stderr.log"));
        return process;
    }

    private async Task WaitAsync(Process process, string name, string url, CancellationToken token, string? apiKey = null)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromMinutes(3))
        {
            token.ThrowIfCancellationRequested();
            if (HasExited)
            {
                throw new InvalidOperationException(
                    $"A local service stopped while starting {name}. Check your settings and the logs.");
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (apiKey is not null)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }

                using var response = await _client.SendAsync(request, token);
                if (response.StatusCode == HttpStatusCode.OK && !process.HasExited)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // The server may still be loading.
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
            }

            await Task.Delay(400, token);
        }

        throw new TimeoutException($"{name} did not start within three minutes. Check the logs.");
    }

    public void Stop()
    {
        foreach (var process in _processes.AsEnumerable().Reverse().ToArray())
        {
            if (!process.HasExited && process.StartInfo.RedirectStandardInput)
            {
                process.StandardInput.Close();
                process.WaitForExit(5000);
            }

            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }

                if (!process.WaitForExit(5000))
                {
                    throw new TimeoutException("A local service is still running. Please try again.");
                }
            }

            _processes.Remove(process);
            process.Dispose();
        }

        // Let the last lines reach the files.
        Task.WaitAll([.. _logs], TimeSpan.FromSeconds(2));
        _logs.Clear();
    }

    public void Dispose()
    {
        try
        {
            Stop();
        }
        finally
        {
            _job?.Dispose();
            _client.Dispose();
        }
    }
}
