using System.Net;
using System.Text.Json;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Tests.Application;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

/// <summary>Checks that the API only sends memories online as far as the user agreed.</summary>
public sealed class OnlineMemoryTests
{
    private static readonly MemorySearchResult Unchecked = Create("Found by strict search");
    private static readonly MemorySearchResult Checked = Create("Chosen by the local model");

    private readonly OnlineChatTests.StubOnlineProvider _online = new(OnlineProvider.OpenAi);

    [Theory]
    [InlineData(null, false)]
    [InlineData("Off", false)]
    [InlineData("true", false)]
    [InlineData("2", false)]
    [InlineData("Unchecked", true)]
    public async Task SendsNoMemoriesUnlessTheUserAgreed(string? use, bool sends)
    {
        using var factory = new FoxMemApiFactory(managed: true);
        using var client = CreateClient(factory);
        using var response = await SendAsync(client, use);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = Assert.Single(_online.Memories);
        Assert.Equal(sends, text?.Contains(Unchecked.Memory.Content) == true);
        Assert.Equal(sends, text is not null);
        Assert.Equal(sends ? [Unchecked.Memory.Id.ToString()] : [], ReadHeader(response));
        // The memories never go in the messages, as the next message would then send them again.
        Assert.Single(Assert.Single(_online.Requests)["messages"]!.AsArray());
    }

    [Fact]
    public async Task RefusesUncheckedMemoriesUntilTheUserAgreesToThem()
    {
        // No model is loaded, and trying to load one would fail in this test.
        using var factory = new FoxMemApiFactory(managed: true);
        using var client = CreateClient(factory);
        using var response = await SendAsync(client, "Checked");
        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Contains("online_memories_unchecked",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(ReadHeader(response));
        Assert.Empty(_online.Requests);
    }

    [Theory]
    [InlineData("Checked", false, "checked")]
    [InlineData("Unchecked", false, "checked")]
    [InlineData("Checked", true, null)]
    [InlineData("Unchecked", true, "unchecked")]
    public async Task PrefersMemoriesThatALocalModelChecked(string use, bool fails, string? expected)
    {
        using var factory = new FoxMemApiFactory();
        using var client = CreateClient(factory, new StubReranker(fails));
        using var response = await SendAsync(client, use);
        Assert.Equal(expected is null ? HttpStatusCode.PreconditionRequired : HttpStatusCode.OK, response.StatusCode);
        if (expected is not null)
        {
            var memory = expected == "checked" ? Checked : Unchecked;
            Assert.Contains(memory.Memory.Content, Assert.Single(_online.Memories));
            Assert.Equal([memory.Memory.Id.ToString()], ReadHeader(response));
        }
        else
        {
            Assert.Empty(_online.Requests);
        }
    }

    [Fact]
    public async Task SaysSoWhenNoMemoriesAreRelated()
    {
        using var factory = new FoxMemApiFactory();
        using var client = CreateClient(factory, new StubReranker(false, []));
        using var response = await SendAsync(client, "Unchecked");
        // The local model decided that none are related, so strict search must not add any.
        Assert.Null(Assert.Single(_online.Memories));
        Assert.Equal(["none"], ReadHeader(response));
    }

    [Fact]
    public async Task ListsTheMemoriesEvenIfTheProviderFails()
    {
        using var factory = new FoxMemApiFactory();
        using var client = CreateClient(factory);
        _online.Answer = () => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("{}") };
        using var response = await SendAsync(client, "Unchecked");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal([Unchecked.Memory.Id.ToString()], ReadHeader(response));
    }

    [Fact]
    public async Task AlwaysOnlyWorksWhileTheSettingIsOn()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: true);
        using var client = CreateClient(factory);
        using var refused = await SendAsync(client, "Always");
        Assert.Equal(HttpStatusCode.PreconditionRequired, refused.StatusCode);
        Assert.Empty(_online.Requests);

        // Holding the API key is not enough to turn this on.
        using var forged = await client.PutAsJsonAsync("/api/online/openai/memories", new OnlineSwitch(true), ct);
        Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(client, "openai/memories", true));
        Assert.True(Assert.Single((await client.GetFromJsonAsync<OnlineProviderStatus[]>("/api/online", ct))!).AlwaysMemories);
        Assert.Equal(["openai"],
            (await client.GetFromJsonAsync<OnlineLimitStatus>("/api/online/limits", ct))!.AlwaysMemories!);
        using var sent = await SendAsync(client, "Always");
        Assert.Contains(Unchecked.Memory.Content, Assert.Single(_online.Memories));

        // Turning the provider off also turns this off, and it can't come on by itself.
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(client, "openai", false));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await PutAsync(client, "openai/memories", true));
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(client, "openai", true));
        using var off = await SendAsync(client, "Always");
        Assert.Equal(HttpStatusCode.PreconditionRequired, off.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await PutAsync(client, "unknown/memories", true));
    }

    [Fact]
    public async Task AChatListsTheMemoriesThatWereSentButKeepsNoCopy()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var store = factory.Services.GetRequiredService<IMemoryStore>();
        var memories = new[] { "Kept", "Changed", "Deleted" }.Select(content => new Memory
        {
            UserId = "local",
            Content = content,
            Type = MemoryType.Semantic,
            UpdatedAt = DateTimeOffset.UnixEpoch
        }).ToArray();
        foreach (var memory in memories)
        {
            await store.UpsertAsync(memory, ct);
        }

        using var created = await client.PostAsJsonAsync("/api/chat-sessions", new { model = "online:openai/model" }, ct);
        var path = $"/api/chat-sessions/{(await created.Content.ReadFromJsonAsync<ChatSession>(ct))!.Id}";
        async Task<HttpStatusCode> AppendAsync(int count, string role, string? model, IEnumerable<Guid>? ids)
        {
            using var response = await client.PostAsJsonAsync(path + "/messages",
                new { expectedCount = count, role, content = "Text", model, memories = ids }, ct);
            return response.StatusCode;
        }

        var ids = memories.Select(m => m.Id).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, await AppendAsync(0, "user", null, ids));
        Assert.Equal(HttpStatusCode.OK, await AppendAsync(0, "user", null, null));
        Assert.Equal(HttpStatusCode.BadRequest, await AppendAsync(1, "assistant", "local", ids));
        Assert.Equal(HttpStatusCode.BadRequest,
            await AppendAsync(1, "assistant", "online:openai/model", Enumerable.Range(0, 6).Select(_ => Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.OK, await AppendAsync(1, "assistant", "online:openai/model", ids));
        await store.UpsertAsync(memories[1] with { Content = "New text", UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1) }, ct);
        await store.DeleteAsync("local", memories[2].Id, ct);

        var detail = await client.GetFromJsonAsync<ChatSessionDetail>(path, ct);
        Assert.Null(detail!.Messages[0].Memories);
        Assert.Equal([new SentMemory(ids[0], "Kept", false), new SentMemory(ids[1], "New text", true),
            new SentMemory(ids[2], null, false)], detail.Messages[1].Memories!);

        // A new reply replaces the list, and an empty one means that none were related.
        using var replaced = await client.PutAsJsonAsync(path + "/reply", new
        {
            previous = detail.Messages[1].CreatedAt,
            content = "New",
            model = "online:openai/model",
            memories = Array.Empty<Guid>()
        }, ct);
        replaced.EnsureSuccessStatusCode();
        Assert.Empty((await client.GetFromJsonAsync<ChatSessionDetail>(path, ct))!.Messages[1].Memories!);
    }

    private HttpClient CreateClient(FoxMemApiFactory factory, IMemoryReranker? reranker = null) =>
        OnlineChatTests.CreateClient(factory, OnlineChatTests.CreateAccess(factory), services =>
        {
            services.AddScoped(_ => new StrictMemoryRetriever(new StrictMemoryRetrieverTests.StubRetriever([]),
                new StrictMemoryRetrieverTests.StubRetriever([Unchecked])));
            services.AddScoped<IMemoryRetriever>(_ => reranker is null
                ? new StrictMemoryRetrieverTests.StubRetriever([Create("Not checked by anything")])
                : new RerankingMemoryRetriever(new StrictMemoryRetrieverTests.StubRetriever([Checked, Unchecked]), reranker));
        }, _online);

    private static MemorySearchResult Create(string content) =>
        new(new Memory { UserId = "local", Content = content, Type = MemoryType.Semantic }, 0.9);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string? use)
    {
        using var request = FoxMemApiFactory.WebRequest(HttpMethod.Post, "/v1/chat/completions",
            new { model = "online:openai/model", messages = new[] { new { role = "user", content = "walnut desks" } } });
        if (use is not null)
        {
            request.Headers.Add("X-FoxMem-Online-Memories", use);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<HttpStatusCode> PutAsync(HttpClient client, string path, bool on)
    {
        using var response = await client.SendAsync(FoxMemApiFactory.WebRequest(HttpMethod.Put,
            "/api/online/" + path, new OnlineSwitch(on)), TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private static string[] ReadHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-FoxMem-Memories", out var values) ? [.. values] : [];

    private sealed class StubReranker(bool fails, MemorySearchResult[]? chosen = null) : IMemoryReranker
    {
        public Task<IReadOnlyList<MemorySearchResult>> RerankAsync(string query,
            IReadOnlyList<MemorySearchResult> candidates, CancellationToken cancellationToken = default) => fails
                ? throw new JsonException()
                : Task.FromResult<IReadOnlyList<MemorySearchResult>>(chosen ?? [Checked]);
    }
}
