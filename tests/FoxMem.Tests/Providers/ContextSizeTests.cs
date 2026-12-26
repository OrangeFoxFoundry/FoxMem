using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FoxMem.Providers.OpenAI;

namespace FoxMem.Tests.Providers;

public sealed class ContextSizeTests
{
    [Fact]
    public async Task ReadsTheContextSizeAndTokenCountFromLlamaServer()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = Create(HttpStatusCode.OK,
            """{"default_generation_settings":{"n_ctx":8192},"input_tokens":18}""", out var paths);
        var provider = new OpenAiCompatibleProvider(client);
        Assert.Equal(8192, await provider.GetContextSizeAsync(ct));
        Assert.Equal(18, await provider.CountTokensAsync(new JsonObject(), ct));
        Assert.Equal(["/props", "/v1/chat/completions/input_tokens"], paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "[]")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"default_generation_settings":{"n_ctx":0},"input_tokens":"x"}""")]
    public async Task ReportsNothingWhenTheServerDoesNotSupportIt(HttpStatusCode code, string body)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = Create(code, body, out _);
        var provider = new OpenAiCompatibleProvider(client);
        Assert.Null(await provider.GetContextSizeAsync(ct));
        Assert.Null(await provider.CountTokensAsync(new JsonObject(), ct));
    }

    private static HttpClient Create(HttpStatusCode code, string body, out List<string> paths)
    {
        paths = [];
        return new HttpClient(new StubHandler(code, body, paths)) { BaseAddress = new Uri("http://127.0.0.1:8080/v1/") };
    }

    private sealed class StubHandler(HttpStatusCode code, string body, List<string> paths) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(code)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
