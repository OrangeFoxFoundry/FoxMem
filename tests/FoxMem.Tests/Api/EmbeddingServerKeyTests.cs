using FoxMem.Api.DependencyInjection;
using FoxMem.Core.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Api;

public sealed class EmbeddingServerKeyTests : IDisposable
{
    private readonly string _online = Directory.CreateTempSubdirectory("foxmem-embed-key-").FullName;

    [Fact]
    public void EmbeddingClientSendsTheConfiguredKey()
    {
        using var client = BuildEmbeddingClient("secret-embedding-key");

        Assert.Equal("Bearer", client.DefaultRequestHeaders.Authorization?.Scheme);
        Assert.Equal("secret-embedding-key", client.DefaultRequestHeaders.Authorization?.Parameter);
    }

    [Fact]
    public void EmbeddingClientSendsNoKeyWhenNoneIsConfigured()
    {
        using var client = BuildEmbeddingClient(apiKey: null);

        Assert.Null(client.DefaultRequestHeaders.Authorization);
    }

    private HttpClient BuildEmbeddingClient(string? apiKey)
    {
        var settings = new Dictionary<string, string?>
        {
            ["FoxMem:Online:Folder"] = _online,
            ["FoxMem:Embeddings:Enabled"] = "true",
            ["FoxMem:Embeddings:BaseUrl"] = "http://127.0.0.1:8081/v1/",
            ["FoxMem:Embeddings:Model"] = "nomic-embed-text-v1.5",
            ["FoxMem:Embeddings:SpaceId"] = "nomic-embed-text-v1.5-f16-mean-v1",
            ["FoxMem:Embeddings:Dimensions"] = "768",
            ["FoxMem:Embeddings:ApiKey"] = apiKey
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddFoxMemProviders(configuration);
        var provider = services.BuildServiceProvider();

        // AddHttpClient<IEmbeddingProvider, ...> registers the typed client under the interface's name.
        return provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IEmbeddingProvider));
    }

    public void Dispose() => Directory.Delete(_online, true);
}
