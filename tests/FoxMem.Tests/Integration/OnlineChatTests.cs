using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Api.Endpoints;
using FoxMem.Application.Memory;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;
using FoxMem.Tests.Providers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FoxMem.Tests.Integration;

public sealed class OnlineChatTests
{
    private const string Key = "sk-test-not-a-real-key-0123456789-0123456789";
    private const string Reply = """{"choices":[{"finish_reason":"stop","message":{"content":"Online reply"}}]}""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendsOnlyTheChatToTheChosenProvider(bool managed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: managed);
        var chosen = new StubOnlineProvider(OnlineProvider.OpenAi);
        var other = new StubOnlineProvider(OnlineProvider.Anthropic);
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
        var online = new StubOnlineProvider(OnlineProvider.OpenAi);
        using var client = CreateClient(factory, online);
        using var response = await SendAsync(client, model, header);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(online.Requests);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Fact]
    public async Task OnlineProvidersAreOffByDefault()
    {
        // Anthropic's package would otherwise use these instead of FoxMem's own settings.
        Environment.SetEnvironmentVariable("ANTHROPIC_CUSTOM_HEADERS", "X-Test: 1");
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        // The launcher asks for the keys of these providers, so the two lists must match.
        Assert.Equal(OnlineProvider.Available,
            factory.Services.GetServices<IOnlineChatProvider>().Select(p => p.Provider));
        Assert.Null(Environment.GetEnvironmentVariable("ANTHROPIC_CUSTOM_HEADERS"));
        var listed = await client.GetFromJsonAsync<OnlineProviderStatus[]>("/api/online",
            TestContext.Current.CancellationToken);
        Assert.NotEmpty(listed!);
        Assert.DoesNotContain(listed!, p => p.On || p.HasKey);
        using var response = await SendAsync(client, "online:anthropic/claude-opus-5-6", "true");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Fact]
    public async Task LocalModelsWithASimilarNameStayLocal()
    {
        using var factory = new FoxMemApiFactory();
        var online = new StubOnlineProvider(OnlineProvider.OpenAi);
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

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RefusesAProviderThatIsOffOrHasNoKey(bool isOn, bool hasKey)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        var access = CreateAccess(factory);
        access.SetOn(OnlineProvider.OpenAi, isOn);
        if (!hasKey)
        {
            access.RemoveKey(OnlineProvider.OpenAi);
        }

        var online = new StubOnlineProvider(OnlineProvider.OpenAi);
        using var client = CreateClient(factory, access, online);
        using var response = await SendAsync(client, "online:openai/model", "true");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(online.Requests);

        var listed = await client.GetFromJsonAsync<JsonElement>("/api/online/models", ct);
        Assert.Empty(listed.GetProperty("models").EnumerateArray());
        Assert.Empty(listed.GetProperty("failed").EnumerateArray());
        Assert.Equal(0, online.ModelLists);
    }

    [Fact]
    public async Task TurningAProviderOnNeedsAKeyAndTheKeyIsNeverReturned()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        var access = CreateAccess(factory);
        access.SetOn(OnlineProvider.OpenAi, false);
        access.RemoveKey(OnlineProvider.OpenAi);
        using var client = CreateClient(factory, access, new StubOnlineProvider(OnlineProvider.OpenAi));

        using var refused = await client.PutAsJsonAsync("/api/online/openai", new OnlineSwitch(true), ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.False(access.IsOn(OnlineProvider.OpenAi));

        access.SaveKey(OnlineProvider.OpenAi, Key);
        using var accepted = await client.PutAsJsonAsync("/api/online/openai", new OnlineSwitch(true), ct);
        accepted.EnsureSuccessStatusCode();
        var text = await client.GetStringAsync("/api/online", ct);
        Assert.Equal([new OnlineProviderStatus("openai", "OpenAI", HasKey: true, On: true)],
            JsonSerializer.Deserialize<OnlineProviderStatus[]>(text, JsonSerializerOptions.Web)!);
        Assert.DoesNotContain(Key, text);

        using var unknown = await client.PutAsJsonAsync("/api/online/anthropic", new OnlineSwitch(true), ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task ListsModelsFromProvidersThatWorkAndNamesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = CreateClient(factory, new StubOnlineProvider(OnlineProvider.OpenAi),
            new StubOnlineProvider(OnlineProvider.Anthropic) { FailModels = true });
        var listed = await client.GetStringAsync("/api/online/models", ct);
        Assert.Equal("""{"models":[{"id":"online:openai/model","name":"Model"}],"failed":["Anthropic"]}""", listed);

        // Other apps use this list, and they cannot use online models.
        Assert.DoesNotContain("online:", await client.GetStringAsync("/v1/models", ct));
    }

    [Theory]
    [InlineData("local", "online:openai/a", true)]
    [InlineData("online:openai/a", "online:anthropic/b", true)]
    [InlineData("openai/gpt-oss-20b", "online:openai/a", true)]
    [InlineData("online:openai/a", "online:openai/b", false)]
    [InlineData("online:openai/a", "local", false)]
    [InlineData("local", "other", false)]
    public async Task AChatCannotMoveToANewProviderWithoutConfirming(string from, string to, bool needsConfirming)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var created = await client.PostAsJsonAsync("/api/chat-sessions", new { model = from }, ct);
        var path = $"/api/chat-sessions/{(await created.Content.ReadFromJsonAsync<ChatSession>(ct))!.Id}";

        using var first = await client.PutAsJsonAsync(path + "/model", new { previous = from, model = to }, ct);
        Assert.Equal(needsConfirming ? HttpStatusCode.PreconditionRequired : HttpStatusCode.NoContent, first.StatusCode);
        if (!needsConfirming)
        {
            return;
        }

        // Claiming that the chat already uses the provider must not avoid the question.
        using var wrong = await client.PutAsJsonAsync(path + "/model", new { previous = to + "x", model = to }, ct);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(from, (await client.GetFromJsonAsync<ChatSessionDetail>(path, ct))!.Session.Model);

        using var confirmed = await client.PutAsJsonAsync(path + "/model",
            new { previous = from, model = to, confirmOnline = true }, ct);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
    }

    [Fact]
    public async Task ComparingAMemoryInAnOnlineChatNeverLoadsAModelOrGoesOnline()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: true);
        var online = new StubOnlineProvider(OnlineProvider.OpenAi);
        using var client = CreateClient(factory, online);
        using var response = await client.PostAsJsonAsync("/api/memories/compare",
            new { model = "online:openai/model", content = "Rear axle nut is 88 Nm" }, ct);
        // Trying to load a model would fail in this test and return a different code.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(online.Requests);
    }

    /// <summary>Every provider is on and has a key.</summary>
    private static OnlineAccess CreateAccess(FoxMemApiFactory factory)
    {
        var access = OnlineAccessTests.CreateWithoutEncryption(
            Path.Combine(Path.GetDirectoryName(factory.DatabasePath)!, "online"));
        foreach (var provider in new[] { OnlineProvider.OpenAi, OnlineProvider.Anthropic })
        {
            access.SaveKey(provider, Key);
            access.SetOn(provider, true);
        }

        return access;
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(25_000, 2)]
    public async Task LeavesOutOldMessagesPastTheSendLimit(int? limit, int omitted)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        var online = new StubOnlineProvider(OnlineProvider.OpenAi);
        using var client = CreateClient(factory, online);
        if (limit is not null)
        {
            using var changed = await client.PutAsJsonAsync("/api/online/send-limit", new OnlineSendLimit(limit.Value), ct);
            changed.EnsureSuccessStatusCode();
        }

        // Each message is about 12,000 tokens. The question and reply go together.
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "online:openai/model",
                messages = new[] { "user", "assistant", "user" }.Select(role => new { role, content = new string('a', 30_000) })
            })
        };
        request.Headers.Add("X-FoxMem-Online", "true");
        using var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3 - omitted, Assert.Single(online.Requests)["messages"]!.AsArray().Count);
        Assert.Equal(omitted > 0 ? ["2"] : [], response.Headers.TryGetValues("X-FoxMem-Omitted-Messages", out var values)
            ? values : []);
    }

    [Fact]
    public async Task RefusesASendLimitThatIsNotListed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = CreateClient(factory);
        using var response = await client.PutAsJsonAsync("/api/online/send-limit", new OnlineSendLimit(1_000_000), ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(new OnlineSendLimit(50_000), await client.GetFromJsonAsync<OnlineSendLimit>("/api/online/send-limit", ct));
    }

    internal static HttpClient CreateClient(FoxMemApiFactory factory, params IOnlineChatProvider[] providers) =>
        CreateClient(factory, CreateAccess(factory), providers);

    private static HttpClient CreateClient(FoxMemApiFactory factory, OnlineAccess access,
        params IOnlineChatProvider[] providers)
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(access);
            // These tests must never use a real provider.
            services.RemoveAll<IOnlineChatProvider>();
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

    private sealed class StubOnlineProvider(OnlineProvider provider) : IOnlineChatProvider
    {
        public OnlineProvider Provider => provider;
        public bool FailModels { get; init; }
        public int ModelLists { get; private set; }
        public List<JsonObject> Requests { get; } = [];

        public Task<IReadOnlyList<OnlineModelName>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            ModelLists++;
            return FailModels ? throw new HttpRequestException("Refused")
                : Task.FromResult<IReadOnlyList<OnlineModelName>>([new("model", "Model")]);
        }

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
