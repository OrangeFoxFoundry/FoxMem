using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Providers.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FoxMem.Tests.Integration;

public sealed class FoxMemApiFactory : WebApplicationFactory<Program>
{
    public const string ApiKey =
        "foxmem-integration-test-key-not-for-production";

    // The per-run secret that marks a request as coming from the FoxMem web app.
    public const string WebKey =
        "foxmem-integration-test-web-key-not-for-production";

    private readonly bool _resolutionEnabled;
    private readonly bool _managed;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "FoxMem.IntegrationTests",
        Guid.NewGuid().ToString("N"));

    public StubLlmProvider Provider { get; } = new();

    public string DatabasePath => Path.Combine(_directory, "foxmem.db");

    public FoxMemApiFactory(bool resolutionEnabled = true, bool managed = false)
    {
        _resolutionEnabled = resolutionEnabled;
        _managed = managed;

        Directory.CreateDirectory(_directory);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(configuration =>
        {
            configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["FoxMem:ApiKey"] = ApiKey,
                    ["FoxMem:WebKey"] = WebKey,
                    ["FoxMem:DatabasePath"] = DatabasePath,
                    ["FoxMem:Online:Folder"] = Path.Combine(_directory, "online"),
                    ["FoxMem:Models:Folder"] = Path.Combine(_directory, "models"),
                    ["FoxMem:Models:Server"] = _managed ? Path.Combine(_directory, "unused-server") : null,

                    ["FoxMem:Provider:BaseUrl"] = "http://127.0.0.1:8080/v1/",

                    ["FoxMem:Learning:Enabled"] = "false",
                    ["FoxMem:Embeddings:Enabled"] = "false",
                    ["FoxMem:Reranking:Enabled"] = "false",

                    ["FoxMem:Resolution:Enabled"] = _resolutionEnabled ? "true" : "false",

                    ["FoxMem:Resolution:Model"] = "test-model",
                    ["FoxMem:Resolution:EnableThinking"] = "false",
                    ["FoxMem:Resolution:ComparisonLimit"] = "8"
                });
        });

        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        if (_managed)
        {
            return;
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmProvider>();

            services.AddSingleton<ILlmProvider>(Provider);
        });
    }

    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient();

        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);

        return client;
    }

    /// <summary>A request that carries the web key, as the FoxMem web app would send it.</summary>
    public static HttpRequestMessage WebRequest(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-FoxMem-Web", WebKey);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && Directory.Exists(_directory))
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // SQLite connection pooling may temporarily
                // retain file handles on Windows.
            }
        }
    }

    public sealed class StubLlmProvider : ILlmProvider
    {
        public int ChatCalls { get; private set; }
        public int? ContextSize { get; set; }
        public JsonObject? LastRequest { get; private set; }

        /// <summary>What the model answers when the request is not streamed.</summary>
        public Func<JsonObject, string> Reply { get; set; } = _ => """{"relationship":"duplicate"}""";

        public static string StreamResponse =>
            "data: {\"choices\":[{\"delta\":{\"content\":\"" + new string('x', 18000) + "\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: [DONE]\n\n";


        public Task<HttpResponseMessage> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Respond("""
                {
                    "data": [
                        {
                            "id": "test-model",
                            "object": "model"
                        }
                    ]
                }
                """);
        }

        public Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ChatCalls++;
            LastRequest = request.DeepClone().AsObject();
            if (request["stream"]?.GetValue<bool>() == true)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(StreamResponse, Encoding.UTF8, "text/event-stream")
                });
            }

            return Respond(JsonSerializer.Serialize(new
            {
                choices = new[] { new { finish_reason = "stop", message = new { content = Reply(request) } } }
            }));
        }

        public Task<int?> GetContextSizeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ContextSize);

        // One token per character keeps the arithmetic in tests obvious.
        public Task<int?> CountTokensAsync(JsonObject request, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(request["messages"]!.AsArray().Sum(m => m!["content"]!.GetValue<string>().Length));

        private static Task<HttpResponseMessage> Respond(string json)
        {
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
        }
    }
}
