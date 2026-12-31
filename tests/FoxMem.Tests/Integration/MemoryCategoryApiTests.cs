using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

public sealed class MemoryCategoryApiTests : IDisposable
{
    private const string Bike = """{"subject":"vehicles.motorcycle","type":"semantic","tags":["motorbike","bike"]}""";

    private readonly FoxMemApiFactory _factory = new();
    private readonly HttpClient _client;

    public MemoryCategoryApiTests()
    {
        _client = _factory.CreateAuthenticatedClient();
        _factory.Provider.Reply = _ => Bike;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SuggestingSendsOneMemoryToTheLocalModelAndSavesNothing()
    {
        var memory = await AddAsync("I ride a Tiger 900");
        await AddAsync("Something private");

        var suggestion = await SuggestAsync(memory.Id, "projects.foxmem");

        Assert.Equal("vehicles.motorcycle", suggestion.Subject);
        Assert.Equal(["motorbike", "bike"], suggestion.Tags);
        var request = _factory.Provider.LastRequest!;
        Assert.False(request["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        var sent = request["messages"]!.ToJsonString();
        Assert.Contains("Tiger 900", sent);
        Assert.Contains("projects.foxmem", sent);
        Assert.DoesNotContain("private", sent);
        Assert.Null((await GetAsync(memory.Id)).Subject);
        Assert.Null(await new MemoryCategoryApiClient(_client).GetUndoAsync(Ct));
    }

    [Theory]
    [InlineData("The router password is on the fridge", HttpStatusCode.UnprocessableEntity)]
    [InlineData(null, HttpStatusCode.NotFound)]
    [InlineData("Bad reply", HttpStatusCode.BadGateway)]
    [InlineData("Not JSON", HttpStatusCode.BadGateway)]
    public async Task SuggestingExplainsWhyItCannot(string? content, HttpStatusCode expected)
    {
        _factory.Provider.Reply = _ => content == "Not JSON" ? "Sorry!" : """{"subject":"x","type":"y","tags":[]}""";
        var id = content is null ? Guid.NewGuid() : (await AddAsync(content)).Id;
        using var response = await PostAsync(id);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task UndoWorksWithoutALocalModelButSuggestingDoesNot()
    {
        using var factory = new FoxMemApiFactory(resolutionEnabled: false);
        using var client = factory.CreateAuthenticatedClient();
        using var created = await client.PostAsJsonAsync("/api/memories", new { content = "Tea", type = "semantic" }, Ct);
        var memory = (await created.Content.ReadFromJsonAsync<MemoryDto>(Ct))!;
        using var response = await client.PostAsJsonAsync(
            $"/api/memories/{memory.Id}/suggest-categories", new { }, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var api = new MemoryCategoryApiClient(client);
        Assert.Equal([memory.Id], await api.ApplyAsync(Guid.NewGuid(),
            [new(memory.Id, memory.UpdatedAt, "semantic", "food.tea", ["drinks"])], Ct));
        Assert.Equal(1, await api.UndoAsync(Ct));

        using var page = new OrganiseViewModel(new FoxMemApiClient(client), api, new ChatApiClient(client));
        await page.StartAsync(() => Task.CompletedTask);
        Assert.StartsWith("No local model is ready.", page.Error);
        Assert.False(page.IsRunning);
    }

    [Theory]
    [InlineData("""{"runId":"00000000-0000-0000-0000-000000000000","changes":[]}""")]
    [InlineData("""{"runId":"5f4dcc3b-5aa7-65d6-1d83-27deb882cf99","changes":[]}""")]
    [InlineData("""{"runId":"5f4dcc3b-5aa7-65d6-1d83-27deb882cf99","changes":[null]}""")]
    [InlineData("""{"runId":"5f4dcc3b-5aa7-65d6-1d83-27deb882cf99","changes":[{"subject":"a.b"}]}""")]
    [InlineData("""{"runId":"5f4dcc3b-5aa7-65d6-1d83-27deb882cf99","changes":[{"type":"semantic","tags":[" "]}]}""")]
    public async Task InvalidChangesAreRejected(string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync("/api/memories/categories", content, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ThePageSuggestsAcceptsAndUndoes()
    {
        var bike = await AddAsync("I ride a Tiger 900");
        var tea = await AddAsync("I drink rooibos");
        var filed = await AddAsync("I prefer metric units", "preferences.units");
        await AddAsync("Old", expired: true);
        _factory.Provider.Reply = request => request["messages"]![1]!.ToJsonString().Contains("rooibos")
            ? """{"subject":"food.drinks","type":"semantic","tags":["tea"]}""" : Bike;

        using var page = CreatePage();
        await page.LoadAsync();
        Assert.Equal((2, 3), (page.UncategorisedCount, page.MemoryCount));
        await page.StartAsync(() => Task.CompletedTask);

        Assert.Null(page.Error);
        Assert.Equal((2, 2, 2), (page.Checked, page.Total, page.Suggestions.Count));
        Assert.DoesNotContain(page.Suggestions, page.IsShared);
        var first = page.Suggestions.Single(s => s.Memory.Id == bike.Id);
        first.Subject = " preferences.units ";
        Assert.True(page.IsShared(first));
        first.Subject = "vehicles.tiger";
        first.Tags = "motorbike, , triumph ";
        await page.ApplyAsync(first);
        Assert.Equal("1 memory updated.", page.Notice);
        await page.ApplyAllAsync();
        Assert.Empty(page.Suggestions);
        Assert.Equal(0, page.UncategorisedCount);

        var saved = await GetAsync(bike.Id);
        Assert.Equal("vehicles.tiger", saved.Subject);
        Assert.Equal(["motorbike", "triumph"], saved.Tags);
        Assert.Equal(2, page.Undo!.Count);

        await page.UndoAsync();
        Assert.Equal("2 memories went back to the earlier categories.", page.Notice);
        Assert.Null(page.Undo);
        Assert.Null((await GetAsync(tea.Id)).Subject);
        Assert.Equal("preferences.units", (await GetAsync(filed.Id)).Subject);
    }

    [Fact]
    public async Task ThePageLeavesAloneWhatItCannotOrNeedNotChange()
    {
        var edited = await AddAsync("I ride a Tiger 900");
        await AddAsync("My password manager is Bitwarden");
        await AddAsync("I also ride", "vehicles.motorcycle", ["bike", "motorbike"]);

        using var page = CreatePage();
        page.ChooseScope(true);
        await page.StartAsync(() => Task.CompletedTask);

        Assert.Equal((3, 1, 1), (page.Checked, page.Unchanged, page.Skipped.Count));
        var suggestion = Assert.Single(page.Suggestions);
        Assert.True(page.IsShared(suggestion));

        // Another tab changes the memory before the suggestion is accepted.
        using var update = await _client.PutAsJsonAsync($"/api/memories/{edited.Id}",
            new { content = "I sold my bike", type = "semantic" }, Ct);
        await page.ApplyAsync(suggestion);
        Assert.StartsWith("0 memories updated.", page.Notice);
        Assert.Null((await GetAsync(edited.Id)).Subject);
    }

    [Fact]
    public async Task ThePageStopsWhenAskedAndWhenTheModelKeepsFailing()
    {
        for (var i = 0; i < 5; i++)
        {
            await AddAsync($"Fact {i}");
        }

        using var page = CreatePage();
        await page.StartAsync(() =>
        {
            if (page.Checked == 2)
            {
                page.Stop();
            }

            return Task.CompletedTask;
        });
        Assert.StartsWith("Stopped.", page.Notice);
        Assert.Equal(2, page.Suggestions.Count);
        Assert.False(page.IsRunning);

        _factory.Provider.Reply = _ => "Sorry!";
        await page.StartAsync(() => Task.CompletedTask);
        Assert.StartsWith("The model failed several times", page.Error);
        Assert.Equal(3, page.Skipped.Count);
        Assert.Empty(page.Suggestions);
    }

    private OrganiseViewModel CreatePage() =>
        new(new FoxMemApiClient(_client), new MemoryCategoryApiClient(_client), new ChatApiClient(_client));

    private Task<HttpResponseMessage> PostAsync(Guid id, params string[] subjects) =>
        _client.PostAsJsonAsync($"/api/memories/{id}/suggest-categories", new { subjects }, Ct);

    private Task<MemoryCategoriesDto> SuggestAsync(Guid id, params string[] subjects) =>
        new MemoryCategoryApiClient(_client).SuggestAsync(id, subjects, Ct);

    private async Task<Memory> GetAsync(Guid id) =>
        (await _factory.Services.GetRequiredService<IMemoryStore>().GetAsync("local", id, Ct))!;

    private async Task<Memory> AddAsync(string content, string? subject = null, string[]? tags = null,
        bool expired = false)
    {
        var memory = new Memory
        {
            UserId = "local",
            Content = content,
            Type = MemoryType.Semantic,
            Subject = subject,
            Tags = tags ?? [],
            ExpiresAt = expired ? DateTimeOffset.UtcNow.AddDays(-1) : null
        };
        await _factory.Services.GetRequiredService<IMemoryStore>().UpsertAsync(memory, Ct);
        return memory;
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
