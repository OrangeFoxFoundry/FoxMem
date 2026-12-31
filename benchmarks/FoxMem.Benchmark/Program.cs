using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using FoxMem.Api.DependencyInjection;
using FoxMem.ModelManagement;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxMem.Benchmark;

internal static class Program
{
    private static readonly string[] Sections = ["extraction", "retrieval", "duplicates", "organise"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Let the run end normally so that it stops the model servers.
            e.Cancel = true;
            stop.Cancel();
        };

        try
        {
            if (args.Except(Sections).Any())
            {
                throw new InvalidOperationException($"Choose from: {string.Join(", ", Sections)}. Leave blank to run all.");
            }

            return await RunAsync(args.Length == 0 ? Sections : args, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Console.Error.WriteLine("Stopped.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException
            or HttpRequestException or OperationCanceledException)
        {
            Console.Error.WriteLine(exception.Message);
        }

        return 1;
    }

    private static async Task<int> RunAsync(string[] sections, CancellationToken cancellationToken)
    {
        var server = GetFile("FOXMEM_LLAMA_SERVER");
        var chatModel = GetFile("FOXMEM_CHAT_MODEL");
        var embeddingModel = GetFile("FOXMEM_EMBEDDING_MODEL");
        CheckPorts();

        var datasetPath = Path.Combine(AppContext.BaseDirectory, "dataset.json");
        var data = BenchmarkData.Load(datasetPath);
        var startedAt = DateTimeOffset.Now;
        // Git ignores this folder.
        var output = Directory.CreateDirectory(Path.Combine("artifacts", "benchmark")).FullName;
        var folder = Directory.CreateTempSubdirectory("foxmem-benchmark-").FullName;
        var results = new List<SectionResult>();

        try
        {
            using var embeddings = StartEmbeddings(server, embeddingModel);
            try
            {
                var warnings = new WarningCounter();
                await using var services = CreateServices(
                    Path.Combine(folder, "benchmark.db"), output, server, chatModel, warnings);
                await using var scope = services.CreateAsyncScope();
                var benchmark = new MemoryBenchmark(scope.ServiceProvider, data, warnings);

                Console.WriteLine($"Loading {Path.GetFileName(chatModel)}. This can take up to three minutes.");
                var runtime = services.GetRequiredService<ModelRuntime>();
                var loading = runtime.AcquireAsync(ModelLibrary.LauncherId, cancellationToken);
                await WaitForEmbeddingsAsync(embeddings, cancellationToken);
                await benchmark.StoreMemoriesAsync(cancellationToken);
                using var lease = await loading;

                foreach (var section in Sections.Intersect(sections))
                {
                    results.AddRange(section switch
                    {
                        "extraction" => [await benchmark.RunExtractionAsync(cancellationToken)],
                        "retrieval" => [await benchmark.RunRetrievalAsync("Retrieval", cancellationToken)],
                        "duplicates" => [await benchmark.RunDuplicatesAsync(cancellationToken)],
                        _ => await benchmark.RunOrganiseAsync(cancellationToken)
                    });
                }
            }
            finally
            {
                embeddings.Kill();
                embeddings.WaitForExit(5000);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }

        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(datasetPath, cancellationToken)));
        var result = new BenchmarkResult(startedAt, Path.GetFileName(chatModel), Path.GetFileName(embeddingModel),
            hash[..12], results);
        Print(result);

        output = Path.Combine(output, startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, JsonOptions), cancellationToken);
        Console.WriteLine($"\nFull results: {output}");

        return results.All(section => section.Metrics[^1].Passed == section.Metrics[^1].Total) ? 0 : 1;
    }

    /// <summary>Uses the API's own services with the settings that both launchers pass.</summary>
    private static ServiceProvider CreateServices(
        string database, string modelFolder, string server, string chatModel, WarningCounter warnings)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FoxMem:Models:Server"] = server,
                ["FoxMem:Models:Chat"] = chatModel,
                // Keeps the user's model settings out of the run. The log of the last model load is saved here.
                ["FoxMem:Models:Folder"] = modelFolder,
                ["FoxMem:Embeddings:Enabled"] = "true",
                ["FoxMem:Embeddings:MinimumSimilarity"] = "0.55",
                ["FoxMem:Reranking:Enabled"] = "true",
                ["FoxMem:Reranking:Model"] = ModelLibrary.LauncherId,
                ["FoxMem:Resolution:Enabled"] = "true",
                ["FoxMem:Resolution:Model"] = ModelLibrary.LauncherId
            })
            .Build();

        return new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(warnings))
            .AddFoxMemStorage(database)
            .AddFoxMemProviders(configuration)
            .AddFoxMemLearning()
            .AddFoxMemRetrieval(configuration)
            .AddFoxMemResolution(configuration)
            .BuildServiceProvider();
    }

    private static string GetFile(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        return File.Exists(path)
            ? Path.GetFullPath(path)
            : throw new InvalidOperationException($"Set {variable} to the full path of the file.");
    }

    private static void CheckPorts()
    {
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        if (listeners.Any(listener => listener.Port is 8080 or 8081))
        {
            throw new InvalidOperationException("Port 8080 or 8081 is in use. Close FoxMem first.");
        }
    }

    /// <summary>Starts the embedding server with the same arguments as Start-FoxMem.ps1.</summary>
    private static Process StartEmbeddings(string server, string model)
    {
        var info = new ProcessStartInfo(server,
        [
            "--model", model, "--alias", "nomic-embed-text-v1.5", "--host", "127.0.0.1", "--port", "8081",
            "--embedding", "--pooling", "mean", "--device", "none", "--n-gpu-layers", "0", "--ctx-size", "2048",
            "--batch-size", "2048", "--ubatch-size", "2048", "--parallel", "1", "--threads", "4"
        ])
        {
            WorkingDirectory = Path.GetDirectoryName(server),
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var process = Process.Start(info)!;
        // A full pipe would block the server.
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task WaitForEmbeddingsAsync(Process process, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var timer = Stopwatch.StartNew();

        while (!process.HasExited && timer.Elapsed < TimeSpan.FromMinutes(3))
        {
            try
            {
                using var response = await client.GetAsync("http://127.0.0.1:8081/health", cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // The server may still be starting.
            }

            await Task.Delay(300, cancellationToken);
        }

        throw new InvalidOperationException("The embedding server did not start. Check FOXMEM_EMBEDDING_MODEL.");
    }

    private static void Print(BenchmarkResult result)
    {
        Console.WriteLine($"\nChat model: {result.ChatModel}");
        Console.WriteLine($"Embedding model: {result.EmbeddingModel}");
        Console.WriteLine($"Dataset: {result.DatasetHash}");

        foreach (var section in result.Sections)
        {
            Console.WriteLine($"\n{section.Name} ({section.Seconds:0} seconds)");
            foreach (var metric in section.Metrics)
            {
                Console.WriteLine($"  {metric.Name,-44} {metric.Passed,3} of {metric.Total}");
            }

            foreach (var item in section.Cases.Where(item => item.Problems.Length > 0))
            {
                Console.WriteLine($"  - {item.Name}");
                foreach (var problem in item.Problems)
                {
                    Console.WriteLine($"      {problem}");
                }
            }
        }
    }
}
