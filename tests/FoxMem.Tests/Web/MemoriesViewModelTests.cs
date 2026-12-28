using System.Net;
using FoxMem.Core.Models;
using FoxMem.Storage.Sqlite;
using FoxMem.Tests.Integration;
using FoxMem.Web.Contracts;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;

namespace FoxMem.Tests.Web;

public sealed class MemoriesViewModelTests
{
    private static readonly MemoryDto Stored = new(Guid.NewGuid(), "drinks", "Prefers tea.", "semantic",
        DateTimeOffset.UnixEpoch, null);

    [Fact]
    public async Task EditingUpdatesSearchAndKeepsOtherFields()
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var original = await AddAsync(client);
        var vectors = await AddVectorAsync(factory, original.Id);
        var page = await OpenAsync(client, original.Id);

        page.BeginEdit();
        page.Draft!.Content = "  Prefers coffee.  ";
        page.Draft.Subject = " ";
        page.Draft.Type = "procedural";
        page.Draft.Tags += "\n\n morning ";
        page.Draft.IsPinned = false;
        await page.SaveAsync();

        Assert.Null(page.ActionError);
        Assert.Null(page.Draft);
        var saved = Assert.Single(await GetMemoriesAsync(client));
        Assert.Equal("Prefers coffee.", saved.Content);
        Assert.Null(saved.Subject);
        Assert.Equal("procedural", saved.Type);
        Assert.Equal(["hot, black", "daily", "morning"], saved.Tags!);
        Assert.False(saved.IsPinned);
        Assert.Equal(original.Importance, saved.Importance);
        Assert.Equal(original.Confidence, saved.Confidence);
        Assert.Equal(original.ExpiresAt, saved.ExpiresAt);
        Assert.Equal(original.CreatedAt, saved.CreatedAt);
        Assert.Equal(original.SourceConversationId, saved.SourceConversationId);
        Assert.Equal(saved.Content, page.SelectedMemory!.Content);

        Assert.Equal(0, await CountMatchesAsync(client, "tea"));
        Assert.Equal(1, await CountMatchesAsync(client, "coffee"));
        Assert.Empty(await vectors.GetAllAsync("local", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddingSavesOnceAndShowsTheMemory()
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        await AddAsync(client);
        var page = new MemoriesViewModel(new FoxMemApiClient(client));
        await page.RefreshAsync(TestContext.Current.CancellationToken);

        page.BeginAdd();
        page.Draft!.Content = " Prefers tea. ";
        await page.SaveAsync();
        Assert.Equal("This memory is already saved.", page.ActionError);

        page.Draft.Content = " Rear nut is 88 Nm ";
        await page.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(page.IsAdding);
        await page.SaveAsync();

        Assert.Null(page.ActionError);
        Assert.False(page.IsAdding);
        Assert.Equal("Rear nut is 88 Nm", page.SelectedMemory!.Content);
        var saved = Assert.Single(await GetMemoriesAsync(client), m => m.Content == "Rear nut is 88 Nm");
        Assert.Equal(page.SelectedId, saved.Id);
        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Null(saved.Subject);
        Assert.Equal("semantic", saved.Type);
        Assert.Equal(1, await CountMatchesAsync(client, "88"));
    }

    [Fact]
    public async Task DeletingNeedsConfirmationAndClearsSearch()
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var original = await AddAsync(client);
        var vectors = await AddVectorAsync(factory, original.Id);
        var page = await OpenAsync(client, original.Id);
        page.SubjectFilter = "drinks";

        await page.DeleteAsync();
        page.BeginDelete();
        page.CancelAction();
        await page.DeleteAsync();
        Assert.Single(await GetMemoriesAsync(client));

        page.BeginDelete();
        await page.DeleteAsync();

        Assert.Null(page.ActionError);
        Assert.Empty(page.Memories);
        Assert.Null(page.SelectedId);
        Assert.Equal("", page.SubjectFilter);
        Assert.Empty(await GetMemoriesAsync(client));
        Assert.Equal(0, await CountMatchesAsync(client, "tea"));
        Assert.Empty(await vectors.GetAllAsync("local", "test", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "The API rejected the changes")]
    [InlineData(HttpStatusCode.NotFound, "This memory no longer exists")]
    [InlineData(HttpStatusCode.InternalServerError, "API returned HTTP 500")]
    [InlineData(null, "The API request timed out")]
    public async Task FailedSaveKeepsTheDraft(HttpStatusCode? status, string expected)
    {
        var page = await OpenAsync(CreateStub(status), Stored.Id);
        page.BeginEdit();
        page.Draft!.Content = "Prefers coffee.";
        await page.SaveAsync();

        Assert.StartsWith(expected, page.ActionError);
        Assert.Equal("Prefers coffee.", page.Draft.Content);
        Assert.Equal(Stored.Content, page.SelectedMemory!.Content);
        Assert.Null(page.Notice);
        Assert.False(page.IsSaving);
    }

    [Fact]
    public async Task BlankTextIsNotSaved()
    {
        var page = await OpenAsync(CreateStub(HttpStatusCode.InternalServerError), Stored.Id);
        page.BeginEdit();
        page.Draft!.Content = " \n";
        await page.SaveAsync();

        Assert.Equal("Enter the text of the memory.", page.ActionError);
        Assert.NotNull(page.Draft);
    }

    [Fact]
    public async Task SelectingAnotherMemoryKeepsUnsavedChanges()
    {
        var page = await OpenAsync(CreateStub(HttpStatusCode.OK), Stored.Id);
        page.BeginEdit();
        page.Select(Guid.NewGuid());

        Assert.Equal(Stored.Id, page.SelectedId);
        Assert.NotNull(page.Draft);
    }

    [Fact]
    public async Task FailedDeleteKeepsTheMemory()
    {
        var page = await OpenAsync(CreateStub(HttpStatusCode.InternalServerError), Stored.Id);
        page.BeginDelete();
        await page.DeleteAsync();

        Assert.Equal("API returned HTTP 500.", page.ActionError);
        Assert.Single(page.Memories);
    }

    [Fact]
    public async Task DeletingAMemoryThatIsAlreadyGoneSucceeds()
    {
        var page = await OpenAsync(CreateStub(HttpStatusCode.NotFound), Stored.Id);
        page.BeginDelete();
        await page.DeleteAsync();

        Assert.Null(page.ActionError);
        Assert.Empty(page.Memories);
    }

    private static async Task<MemoriesViewModel> OpenAsync(HttpClient client, Guid id)
    {
        var page = new MemoriesViewModel(new FoxMemApiClient(client));
        await page.RefreshAsync();
        page.Select(id);
        Assert.NotNull(page.SelectedMemory);
        return page;
    }

    private static async Task<MemoryDto> AddAsync(HttpClient client)
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.PostAsJsonAsync("/api/memories", new
        {
            content = "Prefers tea.",
            type = "semantic",
            subject = "drinks",
            tags = new[] { "hot, black", "daily" },
            importance = 0.85,
            confidence = 0.9,
            isPinned = true,
            expiresAt = DateTimeOffset.UtcNow.AddDays(30),
            sourceConversationId = "conversation-1"
        }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<MemoryDto>(ct))!;
    }

    private static async Task<SqliteVectorStore> AddVectorAsync(FoxMemApiFactory factory, Guid id)
    {
        var ct = TestContext.Current.CancellationToken;
        var vectors = new SqliteVectorStore($"Data Source={factory.DatabasePath};Pooling=False");
        Assert.True(await vectors.UpsertAsync(new MemoryEmbedding("local", id, "test", "hash", [1f, 0f]), ct));
        return vectors;
    }

    private static async Task<MemoryDto[]> GetMemoriesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MemoryDto[]>("/api/memories", TestContext.Current.CancellationToken))!;

    private static async Task<int> CountMatchesAsync(HttpClient client, string query)
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.PostAsJsonAsync("/api/memories/search", new { query, limit = 10 }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<object[]>(ct))!.Length;
    }

    private static HttpClient CreateStub(HttpStatusCode? status) =>
        new(new StubApi(status)) { BaseAddress = new Uri("http://127.0.0.1/") };

    /// <summary>Lists one memory and answers changes with a fixed status, or a timeout when there is none.</summary>
    private sealed class StubApi : HttpMessageHandler
    {
        private readonly HttpStatusCode? _status;

        public StubApi(HttpStatusCode? status)
        {
            _status = status;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new[] { Stored }) });
            }

            return _status is { } status
                ? Task.FromResult(new HttpResponseMessage(status))
                : throw new TaskCanceledException();
        }
    }
}
