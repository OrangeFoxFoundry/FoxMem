using System.Net;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FoxMem.Tests.Integration;

public sealed class FoxMemApiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Health_ReturnsOk(
        bool resolutionEnabled)
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory =
            new FoxMemApiFactory(resolutionEnabled);

        using var client = factory.CreateClient();

        var configuration = factory.Services
            .GetRequiredService<IConfiguration>();

        Assert.Equal(
            factory.DatabasePath,
            configuration["FoxMem:DatabasePath"]);

        using var response = await client.GetAsync(
            "/health", ct);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);
    }

    [Theory]
    [InlineData("/api/memories")]
    [InlineData("/api/memory-candidates?status=all")]
    public async Task ProtectedEndpoints_ReturnOk(
        string endpoint)
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new FoxMemApiFactory();

        using var client =
            factory.CreateAuthenticatedClient();

        using var response = await client.GetAsync(
            endpoint, ct);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_RejectsUnauthenticatedRequest()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new FoxMemApiFactory();

        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/api/memories", ct);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);
    }

    [Fact]
    public async Task ResolutionEndpoint_PersistsAndRetrievesReport()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new FoxMemApiFactory();

        using var client =
            factory.CreateAuthenticatedClient();

        var memory = new Memory
        {
            UserId = "local",
            Subject = "computer.gpu",
            Content = "User owns an RTX 4070 with 12 GB VRAM.",
            Type = MemoryType.Semantic
        };

        var candidate = new StoredMemoryCandidate(
            Id: Guid.NewGuid(),
            UserId: "local",
            Subject: "computer.gpu",
            Content: "User owns an RTX 4070.",
            Type: "semantic",
            Tags: ["gpu"],
            Evidence: "I own an RTX 4070.",
            Importance: 0.8,
            Status: CandidateStatus.Pending,
            CreatedAt: DateTimeOffset.UtcNow);

        // Seed the isolated database using the real stores.
        using (var scope = factory.Services.CreateScope())
        {
            var memoryStore = scope.ServiceProvider
                .GetRequiredService<IMemoryStore>();

            var candidateStore = scope.ServiceProvider
                .GetRequiredService<IMemoryCandidateStore>();

            await memoryStore.UpsertAsync(memory, ct);

            Assert.True(
                await candidateStore.AddAsync(candidate, ct));
        }

        var route =
            $"/api/memory-candidates/{candidate.Id}";

        // Initially there should be no resolution report.
        using var missing = await client.GetAsync(
            $"{route}/resolution", ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            missing.StatusCode);

        // Execute the actual resolution pipeline.
        using var resolveResponse = await client.PostAsync(
            $"{route}/resolve",
            content: null,
            cancellationToken: ct);

        Assert.Equal(
            HttpStatusCode.OK,
            resolveResponse.StatusCode);

        using var resolved = JsonDocument.Parse(
            await resolveResponse.Content.ReadAsStringAsync(ct));

        var report = resolved.RootElement;

        Assert.Equal(
            "review_duplicate",
            report.GetProperty("recommendation").GetString());

        Assert.True(
            report.GetProperty("persisted").GetBoolean());

        Assert.Equal(
            candidate.Id,
            report.GetProperty("candidateId").GetGuid());

        Assert.Equal(
            1,
            report.GetProperty("compared").GetInt32());

        var generatedAt = report
            .GetProperty("generatedAt")
            .GetDateTimeOffset();

        Assert.Equal(1, factory.Provider.ChatCalls);

        // Retrieve the persisted report through HTTP.
        using var getResponse = await client.GetAsync(
            $"{route}/resolution", ct);

        Assert.Equal(
            HttpStatusCode.OK,
            getResponse.StatusCode);

        using var stored = JsonDocument.Parse(
            await getResponse.Content.ReadAsStringAsync(ct));

        var storedReport = stored.RootElement;

        Assert.Equal(
            generatedAt,
            storedReport.GetProperty("generatedAt")
                .GetDateTimeOffset());

        Assert.Equal(
            "review_duplicate",
            storedReport.GetProperty("recommendation")
                .GetString());

        Assert.True(
            storedReport.GetProperty("persisted").GetBoolean());

        var comparison = storedReport
            .GetProperty("comparisons")[0];

        Assert.Equal(
            memory.Id,
            comparison.GetProperty("memoryId").GetGuid());

        Assert.Equal(
            "duplicate",
            comparison.GetProperty("relationship")
                .GetString());

        // Reading a stored report must not invoke the LLM.
        Assert.Equal(1, factory.Provider.ChatCalls);

        // Resolution must leave the candidate pending.
        using var scopeAfter =
            factory.Services.CreateScope();

        var candidateStoreAfter = scopeAfter.ServiceProvider
            .GetRequiredService<IMemoryCandidateStore>();

        var pending = await candidateStoreAfter.GetAsync(
            "local",
            candidate.Id,
            ct);

        Assert.NotNull(pending);
        Assert.Equal(CandidateStatus.Pending, pending.Status);
    }

    [Fact]
    public async Task ResolutionDisabled_DoesNotExposeEndpoint()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory =
            new FoxMemApiFactory(resolutionEnabled: false);

        using var client =
            factory.CreateAuthenticatedClient();

        using var scope = factory.Services.CreateScope();

        Assert.Null(
            scope.ServiceProvider.GetService<IMemoryResolver>());

        using var response = await client.PostAsync(
            $"/api/memory-candidates/{Guid.NewGuid()}/resolve",
            content: null,
            cancellationToken: ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);

        Assert.Equal(0, factory.Provider.ChatCalls);
    }
}
