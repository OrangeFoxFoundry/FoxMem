using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

public sealed class CandidateReviewApiTests
{
    private static StoredMemoryCandidate NewCandidate(string subject, string content) =>
        new(Guid.NewGuid(), "local", subject, content, "semantic",
            ["preference"], content, 0.8, CandidateStatus.Pending, DateTimeOffset.UtcNow);

    [Fact]
    public async Task ApproveAndRejectMoveCandidatesToCorrectLists()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var scope = factory.Services.CreateScope();
        var candidates = scope.ServiceProvider.GetRequiredService<IMemoryCandidateStore>();
        var memoryStore = scope.ServiceProvider.GetRequiredService<IMemoryStore>();

        var approved = NewCandidate("preferences.color", "User likes green.");
        var rejected = NewCandidate("preferences.food", "User likes apples.");
        Assert.True(await candidates.AddAsync(approved, ct));
        Assert.True(await candidates.AddAsync(rejected, ct));

        var pending = await client.GetFromJsonAsync<JsonElement>("/api/memory-candidates", ct);
        Assert.Equal("pending", pending.GetProperty("candidates")[0].GetProperty("status").GetString());
        Assert.Equal(2, (await ListAsync(client, "PeNdInG", ct)).Candidates.Length);
        Assert.Empty(await memoryStore.GetAllAsync("local", ct));

        using var approving = await client.PostAsync($"/api/memory-candidates/{approved.Id}/approve", null, ct);
        Assert.Equal(HttpStatusCode.OK, approving.StatusCode);
        var approval = await approving.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("approved", approval.GetProperty("status").GetString());

        using var rejecting = await client.PostAsync($"/api/memory-candidates/{rejected.Id}/reject", null, ct);
        Assert.Equal(HttpStatusCode.OK, rejecting.StatusCode);
        var rejection = await rejecting.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("rejected", rejection.GetProperty("status").GetString());

        Assert.Empty((await ListAsync(client, "pending", ct)).Candidates);
        Assert.Equal(approved.Id, Assert.Single((await ListAsync(client, "approved", ct)).Candidates).Id);
        Assert.Equal(rejected.Id, Assert.Single((await ListAsync(client, "rejected", ct)).Candidates).Id);
        Assert.Equal(2, (await ListAsync(client, "all", ct)).Count);

        var memory = Assert.Single(await memoryStore.GetAllAsync("local", ct));
        Assert.Equal(approved.Id, memory.Id);
        Assert.Equal(approved.Content, memory.Content);
        Assert.Null(await memoryStore.GetAsync("local", rejected.Id, ct));
    }

    [Theory]
    [InlineData(ReviewRecommendation.New, "review_new")]
    [InlineData(ReviewRecommendation.Duplicate, "review_duplicate")]
    [InlineData(ReviewRecommendation.Conflict, "review_conflict")]
    [InlineData(ReviewRecommendation.Additional, "review_additional")]
    [InlineData(ReviewRecommendation.Uncertain, "review_uncertain")]
    public void RecommendationCodesRoundTrip(ReviewRecommendation recommendation, string code)
    {
        var json = JsonSerializer.Serialize(recommendation);
        Assert.Equal($"\"{code}\"", json);
        Assert.Equal(recommendation, JsonSerializer.Deserialize<ReviewRecommendation>(json));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("pending,approved")]
    [InlineData("unknown")]
    public async Task StatusFilterRejectsInvalidNames(string status)
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.GetAsync($"/api/memory-candidates?status={status}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ApprovingConflictingCandidateNeverOverwritesMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var scope = factory.Services.CreateScope();
        var candidates = scope.ServiceProvider.GetRequiredService<IMemoryCandidateStore>();
        var memoryStore = scope.ServiceProvider.GetRequiredService<IMemoryStore>();

        var memory = new Memory
        {
            UserId = "local",
            Subject = "preferences.color",
            Content = "User likes green.",
            Type = MemoryType.Semantic
        };
        await memoryStore.UpsertAsync(memory, ct);
        var candidate = NewCandidate("preferences.color", "User likes red.");
        Assert.True(await candidates.AddAsync(candidate, ct));

        using var response = await client.PostAsync($"/api/memory-candidates/{candidate.Id}/approve", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(candidate.Id, Assert.Single((await ListAsync(client, "pending", ct)).Candidates).Id);
        Assert.Equal(memory.Content, Assert.Single(await memoryStore.GetAllAsync("local", ct)).Content);
    }

    private static async Task<CandidateList> ListAsync(HttpClient client, string status, CancellationToken ct) =>
        await client.GetFromJsonAsync<CandidateList>($"/api/memory-candidates?status={status}&limit=100", ct)
        ?? throw new InvalidDataException("Missing candidate list.");

    public sealed record CandidateList(StoredMemoryCandidate[] Candidates, int Count);
}
