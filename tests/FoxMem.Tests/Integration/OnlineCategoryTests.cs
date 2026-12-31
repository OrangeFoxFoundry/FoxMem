using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.Providers;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

/// <summary>Checks that memories only go online to be organised after the user agrees to that run.</summary>
public sealed class OnlineCategoryTests : IDisposable
{
    private const string Model = "online:anthropic/model";
    private const string Bike = """{"subject":"vehicles.motorcycle","type":"semantic","tags":["motorbike"]}""";

    // There is no local model, so nothing here can fall back to one.
    private readonly FoxMemApiFactory _factory = new(resolutionEnabled: false);
    private readonly OnlineChatTests.StubOnlineProvider _online = new(OnlineProvider.Anthropic);
    private readonly OnlineAccess _access;
    private readonly HttpClient _client;

    public OnlineCategoryTests()
    {
        _access = OnlineChatTests.CreateAccess(_factory);
        _client = OnlineChatTests.CreateClient(_factory, _access, _online);
        _client.DefaultRequestHeaders.Add("X-FoxMem-Web", FoxMemApiFactory.WebKey);
        _online.Answer = () => Reply(Bike);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendsOnlyThatMemoryAndSubjectsWithoutSecrets()
    {
        var memory = await AddAsync("I ride a Tiger 900");
        await AddAsync("Something private");
        // Models often wrap JSON like this.
        _online.Answer = () => Reply($"```json\n{Bike}\n```");

        var categories = await new MemoryCategoryApiClient(_client).SuggestAsync(memory.Id,
            ["projects.foxmem", "home.wifi_password"], Ct, Model);

        Assert.Equal("vehicles.motorcycle", categories.Subject);
        var request = Assert.Single(_online.Requests);
        Assert.Equal("model", request["model"]!.GetValue<string>());
        var sent = request.ToJsonString();
        Assert.Contains("Tiger 900", sent);
        Assert.Contains("projects.foxmem", sent);
        Assert.DoesNotContain("private", sent);
        Assert.DoesNotContain("wifi_password", sent);
        Assert.False(Assert.Single(_online.Reuse));
    }

    [Theory]
    [InlineData("other app", HttpStatusCode.Forbidden)]
    [InlineData("off", HttpStatusCode.Forbidden)]
    [InlineData("incomplete model", HttpStatusCode.Forbidden)]
    [InlineData("budget", HttpStatusCode.PreconditionRequired)]
    [InlineData("secret", HttpStatusCode.UnprocessableEntity)]
    [InlineData("no model", HttpStatusCode.ServiceUnavailable)]
    public async Task SendsNothingUnlessItMay(string problem, HttpStatusCode expected)
    {
        var memory = await AddAsync(problem == "secret" ? "The router password is on the fridge" : "I ride a Tiger 900");
        var model = problem switch { "incomplete model" => "online:anthropic", "no model" => null, _ => Model };
        switch (problem)
        {
            case "other app":
                _client.DefaultRequestHeaders.Remove("X-FoxMem-Web");
                break;
            case "off":
                _access.SetOn(OnlineProvider.Anthropic, false);
                break;
            case "budget":
                UseUpBudget();
                break;
        }

        using var response = await _client.PostAsJsonAsync($"/api/memories/{memory.Id}/suggest-categories",
            new { subjects = Array.Empty<string>(), model }, Ct);
        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(_online.Requests);
    }

    [Fact]
    public async Task ThePageAsksBeforeEveryRunAndSendsOnlyWhatItAskedAbout()
    {
        var bike = await AddAsync("I ride a Tiger 900");
        await AddAsync("I prefer metric units", "preferences.units");
        // This setting is for chats, so it must not skip the question here.
        _access.SetAlwaysSendsMemories(OnlineProvider.Anthropic, true);

        using var page = await OpenAsync();
        Assert.Null(page.Online);
        page.ChooseModel(Model);
        await StartAsync(page);
        Assert.Empty(_online.Requests);
        Assert.Equal([bike.Id], page.Offer!.Memories);
        Assert.False(page.Offer.IsOverBudget);

        page.CancelOffer();
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.Empty(_online.Requests);

        await StartAsync(page);
        // The user saves another memory in a different tab while the question is open.
        await AddAsync("Saved later");
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.Null(page.Error);
        Assert.Contains("Tiger 900", Assert.Single(_online.Requests).ToJsonString());
        Assert.Single(page.Suggestions);
        Assert.NotNull(page.Spending);

        await StartAsync(page);
        Assert.NotNull(page.Offer);
        Assert.Single(_online.Requests);
        page.ChooseScope(true);
        Assert.Null(page.Offer);

        using var later = await OpenAsync();
        Assert.Null(later.Online);
    }

    [Fact]
    public async Task ThePageStopsAtAProviderErrorAndShowsIt()
    {
        await AddAsync("Fact 1");
        await AddAsync("Fact 2");
        _online.Answer = () => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = JsonContent.Create(new { error = new { message = "Anthropic is very busy." } })
        };

        using var page = await OpenAsync();
        page.ChooseModel(Model);
        await StartAsync(page);
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.StartsWith("Anthropic is very busy. FoxMem stopped", page.Error);
        Assert.Single(_online.Requests);
        Assert.False(page.IsRunning);
    }

    [Fact]
    public async Task ThePageStopsWhenTheBudgetRunsOutAndSaysSoNextTime()
    {
        await AddAsync("Fact 1");
        await AddAsync("Fact 2");
        _online.Answer = () =>
        {
            UseUpBudget();
            return Reply(Bike);
        };

        using var page = await OpenAsync();
        page.ChooseModel(Model);
        await StartAsync(page);
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.StartsWith("This month's budget", page.Error);
        Assert.Single(page.Suggestions);
        Assert.Single(_online.Requests);

        await StartAsync(page);
        Assert.True(page.Offer!.IsOverBudget);
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.Null(page.Error);
        Assert.Equal(3, _online.Requests.Count);
    }

    [Fact]
    public async Task StoppingKeepsTheReplyThatIsAlreadyPaidFor()
    {
        await AddAsync("Fact 1");
        await AddAsync("Fact 2");
        using var page = await OpenAsync();
        _online.Answer = () =>
        {
            page.Stop();
            Assert.True(page.IsStopping);
            return Reply(Bike);
        };

        page.ChooseModel(Model);
        await StartAsync(page);
        await page.AcceptOfferAsync(() => Task.CompletedTask);
        Assert.StartsWith("Stopped.", page.Notice);
        Assert.Single(page.Suggestions);
        Assert.Single(_online.Requests);
    }

    private void UseUpBudget()
    {
        _access.SetLimits(new OnlineLimits(MonthlyBudget: 1));
        new OnlineSpending(Path.Combine(Path.GetDirectoryName(_factory.DatabasePath)!, "online"), TimeProvider.System)
            .Add(2);
    }

    private async Task<OrganiseViewModel> OpenAsync()
    {
        var page = new OrganiseViewModel(new FoxMemApiClient(_client), new MemoryCategoryApiClient(_client),
            new ChatApiClient(_client));
        await Task.WhenAll(page.LoadAsync(), page.LoadOnlineModelsAsync());
        Assert.Equal(Model, Assert.Single(page.OnlineModels).Id);
        return page;
    }

    private static Task StartAsync(OrganiseViewModel page) => page.StartAsync(() => Task.CompletedTask);

    private static HttpResponseMessage Reply(string text)
    {
        var chunk = JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { content = text }, finish_reason = "stop" } },
            usage = new { cost = 0.001m }
        });
        return new HttpResponseMessage
        {
            Content = new StringContent($"data: {chunk}\n\n", Encoding.UTF8, "text/event-stream")
        };
    }

    private async Task<Memory> AddAsync(string content, string? subject = null)
    {
        var memory = new Memory { UserId = "local", Content = content, Type = MemoryType.Semantic, Subject = subject };
        await _factory.Services.GetRequiredService<IMemoryStore>().UpsertAsync(memory, Ct);
        return memory;
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
