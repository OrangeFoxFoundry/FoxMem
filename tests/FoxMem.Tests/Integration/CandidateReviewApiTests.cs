using System.Net;
using System.Net.Http.Json;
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

        Assert.Equal(2, (await ListAsync(client, "pending", ct)).Candidates.Length);
        Assert.Empty(await memoryStore.GetAllAsync("local", ct));

        using var approving = await client.PostAsync(
            $"/api/memory-candidates/{approved.Id}/approve", null, ct);
        Assert.Equal(HttpStatusCode.OK, approving.StatusCode);
        using var rejecting = await client.PostAsync(
            $"/api/memory-candidates/{rejected.Id}/reject", null, ct);
        Assert.Equal(HttpStatusCode.OK, rejecting.StatusCode);

        Assert.Empty((await ListAsync(client, "pending", ct)).Candidates);
        Assert.Equal(approved.Id, Assert.Single((await ListAsync(client, "approved", ct)).Candidates).Id);
        Assert.Equal(rejected.Id, Assert.Single((await ListAsync(client, "rejected", ct)).Candidates).Id);
        Assert.Equal(2, (await ListAsync(client, "all", ct)).Count);

        var memory = Assert.Single(await memoryStore.GetAllAsync("local", ct));
        Assert.Equal(approved.Id, memory.Id);
        Assert.Equal(approved.Content, memory.Content);
        Assert.Null(await memoryStore.GetAsync("local", rejected.Id, ct));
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

        using var response = await client.PostAsync(
            $"/api/memory-candidates/{candidate.Id}/approve", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(candidate.Id, Assert.Single((await ListAsync(client, "pending", ct)).Candidates).Id);
        Assert.Equal(memory.Content, Assert.Single(await memoryStore.GetAllAsync("local", ct)).Content);
    }

    private static async Task<CandidateList> ListAsync(HttpClient client, string status, CancellationToken ct) =>
        await client.GetFromJsonAsync<CandidateList>($"/api/memory-candidates?status={status}&limit=100", ct)
        ?? throw new InvalidDataException("Missing candidate list.");

    public sealed record CandidateList(StoredMemoryCandidate[] Candidates, int Count);
}
