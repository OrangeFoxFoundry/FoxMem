using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace FoxMem.Desktop;

internal sealed class LocalServices : IDisposable
{
    public const string Home = "http://127.0.0.1:5001/";
    private const string Api = "http://127.0.0.1:5000/";
    private readonly List<Process> _processes = [];
    private readonly HttpClient _client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    })
    { Timeout = TimeSpan.FromSeconds(5) };

    public bool HasExited => _processes.Any(process => process.HasExited);

    public async Task StartAsync(LauncherSettings settings, string key, Action<string> status,
        CancellationToken token, string? testDatabase = null)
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

        if (models)
        {
            if (!File.Exists(settings.Server) || !File.Exists(settings.Chat) || !File.Exists(settings.Embeddings))
            {
                throw new InvalidOperationException("Choose llama-server.exe and both model files before starting.");
            }

            status("Loading Qwen...");
            var chat = Start(settings.Server, "--model", settings.Chat, "--alias", "engram-qwen",
                "--host", "127.0.0.1", "--port", "8080", "--n-gpu-layers", "99", "--ctx-size", "8192", "--parallel", "1");
            await WaitAsync(chat, "Qwen", "http://127.0.0.1:8080/health", token);

            token.ThrowIfCancellationRequested();
            status("Loading Nomic...");
            var embeddings = Start(settings.Server, "--model", settings.Embeddings, "--alias", "nomic-embed-text-v1.5",
                "--host", "127.0.0.1", "--port", "8081", "--embedding", "--pooling", "mean", "--device", "none",
                "--n-gpu-layers", "0", "--ctx-size", "2048", "--batch-size", "2048", "--ubatch-size", "2048",
                "--parallel", "1", "--threads", "4");
            await WaitAsync(embeddings, "Nomic", "http://127.0.0.1:8081/health", token);
        }

        status("Starting the memory service...");
        var api = CreateStartInfo(Path.Combine(AppContext.BaseDirectory, "Api", "FoxMem.Api.exe"));
        api.RedirectStandardInput = true;
        api.Environment["FOXMEM_DESKTOP_PIPE"] = "1";
        var env = api.Environment;
        env["FoxMem__ApiKey"] = key;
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
        if (testDatabase != null)
        {
            env["FoxMem__DatabasePath"] = testDatabase;
        }

        token.ThrowIfCancellationRequested();
        var service = Start(api);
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
        var web = CreateStartInfo(Path.Combine(AppContext.BaseDirectory, "Web", "FoxMem.Web.exe"));
        web.RedirectStandardInput = true;
        web.Environment["FOXMEM_DESKTOP_PIPE"] = "1";
        web.Environment["FoxMemWeb__ApiKey"] = key;
        await WaitAsync(Start(web), "FoxMem Web", Home, token);
    }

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

    private Process Start(string file, params string[] arguments)
    {
        var info = CreateStartInfo(file);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return Start(info);
    }

    private Process Start(ProcessStartInfo info)
    {
        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the local service.");
        _processes.Add(process);
        return process;
    }

    private async Task WaitAsync(Process process, string name, string url, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromMinutes(3))
        {
            token.ThrowIfCancellationRequested();
            if (HasExited)
            {
                throw new InvalidOperationException($"A local service stopped while starting {name}. Check your settings.");
            }

            try
            {
                using var response = await _client.GetAsync(url, token);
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

        throw new TimeoutException($"{name} did not start within three minutes.");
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
    }

    public void Dispose()
    {
        Stop();
        _client.Dispose();
    }
}
