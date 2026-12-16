using System.Net;
using System.Text;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Providers.OpenAI;
using Xunit;

namespace FoxMem.Tests.Providers;

public sealed class EmbeddingProviderTests
{
    private static readonly EmbeddingProviderOptions Options =
        new(
            Model: "test-model",
            SpaceId: "test-space-v1",
            Dimensions: 3,
            DocumentPrefix: "search_document: ",
            QueryPrefix: "search_query: ");

    [Theory]
    [InlineData(
        EmbeddingPurpose.Document,
        "search_document: Neovim")]
    [InlineData(
        EmbeddingPurpose.Query,
        "search_query: Neovim")]
    public async Task EmbedAsync_AppliesCorrectPrefix(
        EmbeddingPurpose purpose,
        string expectedInput)
    {
        var handler = new StubHandler(
            """{"data":[{"embedding":[0.1,0.2,0.3]}]}""");

        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(
                "http://127.0.0.1:8081/v1/")
        };

        var provider = new OpenAiEmbeddingProvider(
            client,
            Options);

        var result = await provider.EmbedAsync(
            "Neovim",
            purpose,
            TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(
            handler.RequestBody!);

        Assert.Equal(
            expectedInput,
            request.RootElement
                .GetProperty("input")
                .GetString());

        Assert.Equal(
            "test-model",
            request.RootElement
                .GetProperty("model")
                .GetString());

        Assert.Equal(
            new[] { 0.1f, 0.2f, 0.3f },
            result);

        Assert.Equal("test-space-v1", provider.SpaceId);
        Assert.Equal(3, provider.Dimensions);
    }

    [Theory]
    [InlineData(
        """{"data":[{"embedding":[0.1,0.2]}]}""")]
    [InlineData(
        """{"data":[{"embedding":[0,0,0]}]}""")]
    public async Task EmbedAsync_RejectsInvalidVector(
        string response)
    {
        var handler = new StubHandler(response);

        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(
                "http://127.0.0.1:8081/v1/")
        };

        var provider = new OpenAiEmbeddingProvider(
            client,
            Options);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => provider.EmbedAsync(
                "Neovim",
                EmbeddingPurpose.Document,
                TestContext.Current.CancellationToken));
    }

    private sealed class StubHandler(string response)
        : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage>
            SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!
                .ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    response,
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
