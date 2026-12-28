using System.Net;
using System.Text.Json.Nodes;
using FoxMem.Api.Endpoints;
using FoxMem.Application.Memory;
using FoxMem.Core.Models;
using FoxMem.Providers.Abstractions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

public sealed class OnlineChatTests
{
    private const string Reply = """{"choices":[{"finish_reason":"stop","message":{"content":"Online reply"}}]}""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendsOnlyTheChatToTheChosenProvider(bool managed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: managed);
        var chosen = new StubOnlineProvider("openai");
        var other = new StubOnlineProvider("anthropic");
        using var client = CreateClient(factory, chosen, other);
        using var saved = await client.PostAsJsonAsync("/api/memories",
            new { content = "Prefers walnut desks", type = "semantic", subject = "desk" }, ct);
        saved.EnsureSuccessStatusCode();

        // Managed models have no llama-server in this test, so trying to load one would fail the request.
        using var response = await SendAsync(client, "online:openai/some/model", "true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Online reply", await response.Content.ReadAsStringAsync(ct));
        var request = Assert.Single(chosen.Requests);
        Assert.Equal("some/model", request["model"]!.GetValue<string>());
        var message = Assert.Single(request["messages"]!.AsArray());
        Assert.Equal("walnut desks", message!["content"]!.GetValue<string>());
        Assert.Empty(other.Requests);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Theory]
    [InlineData("online:openai/model", null)]
    [InlineData("online:openai/model", "false")]
    [InlineData("online:unknown/model", "true")]
    [InlineData("online:openai/", "true")]
    [InlineData("online:openai", "true")]
    [InlineData("ONLINE:", "true")]
    public async Task RefusesOnlineModelsWithoutPermissionOrAProvider(string model, string? header)
    {
        using var factory = new FoxMemApiFactory();
        var online = new StubOnlineProvider("openai");
        using var client = CreateClient(factory, online);
        using var response = await SendAsync(client, model, header);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(online.Requests);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Fact]
    public async Task NoOnlineProviderIsAvailableByDefault()
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        Assert.Empty(factory.Services.GetServices<IOnlineChatProvider>());
        using var response = await SendAsync(client, "online:openai/model", "true");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Fact]
    public async Task LocalModelsWithASimilarNameStayLocal()
    {
        using var factory = new FoxMemApiFactory();
        var online = new StubOnlineProvider("openai");
        using var client = CreateClient(factory, online);
        using var response = await SendAsync(client, "openai/gpt-oss-20b", "true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, factory.Provider.ChatCalls);
        Assert.Empty(online.Requests);
    }

    [Fact]
    public void MemoryFeaturesCannotUseAnOnlineProvider()
    {
        // If this fails, a class other than the gateway has a way to send memories or messages online.
        var types = new[] { typeof(ILlmProvider), typeof(MemoryContextBuilder), typeof(GatewayEndpoints), typeof(Memory) }
            .SelectMany(type => type.Assembly.GetTypes()).ToArray();
        Assert.DoesNotContain(types, type => typeof(ILlmProvider).IsAssignableFrom(type) &&
            typeof(IOnlineChatProvider).IsAssignableFrom(type));
        Assert.DoesNotContain(types, type => type.GetConstructors().SelectMany(c => c.GetParameters())
            .Any(p => p.ParameterType == typeof(IOnlineChatProvider) ||
                p.ParameterType.GenericTypeArguments.Contains(typeof(IOnlineChatProvider))));
    }

    [Fact]
    public void OnlineModelIdsSurviveARoundTrip()
    {
        var model = new OnlineModel("anthropic", "model-1");
        Assert.Equal("online:anthropic/model-1", model.ToString());
        Assert.Equal(model, OnlineModel.Parse(model.ToString()));
        Assert.Null(OnlineModel.Parse("Qwen3-14B-Q4_K_M.gguf"));
        Assert.Null(OnlineModel.Parse(null));
    }

    private static HttpClient CreateClient(FoxMemApiFactory factory, params IOnlineChatProvider[] providers)
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            foreach (var provider in providers)
            {
                services.AddSingleton(provider);
            }
        })).CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", FoxMemApiFactory.ApiKey);
        return client;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string model, string? online)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new { model, messages = new[] { new { role = "user", content = "walnut desks" } } })
        };
        if (online is not null)
        {
            request.Headers.Add("X-FoxMem-Online", online);
        }
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private sealed class StubOnlineProvider(string id) : IOnlineChatProvider
    {
        public string Id => id;
        public List<JsonObject> Requests { get; } = [];

        public Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request.DeepClone().AsObject());
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(Reply, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
