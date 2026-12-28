using System.Net;
using System.Text.Json;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace FoxMem.Tests.Integration;

public sealed class SimilarMemoryApiTests
{
    [Fact]
    public async Task FindsTheSameTextAndSimilarMemoriesWithoutTheModel()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var same = await AddAsync(factory, "Rear axle nut is 88 Nm");
        var similar = await AddAsync(factory, "Rear axle nut is 98 Nm");
        await AddAsync(factory, "Prefers tea");
        await AddAsync(factory, "Front axle nut is 60 Nm", expired: true);

        using var response = await client.PostAsJsonAsync("/api/memories/similar",
            new { content = " Rear axle nut is 88 Nm " }, ct);
        var found = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        Assert.Equal(same.Id, found.GetProperty("sameText").GetProperty("id").GetGuid());
        var item = Assert.Single(found.GetProperty("similar").EnumerateArray());
        Assert.Equal(similar.Id, item.GetProperty("id").GetGuid());
        Assert.False(found.GetProperty("mentionsSecret").GetBoolean());
        Assert.Equal(0, factory.Provider.ChatCalls);
    }

    [Theory]
    [InlineData("Rear axle nut is 88 NM", false)]
    [InlineData("My router password is on the fridge", true)]
    public async Task ReportsOnlyExactMatchesAndPossibleSecrets(string content, bool secret)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        await AddAsync(factory, "Rear axle nut is 88 Nm");

        using var response = await client.PostAsJsonAsync("/api/memories/similar", new { content }, ct);
        var found = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        Assert.Equal(JsonValueKind.Null, found.GetProperty("sameText").ValueKind);
        Assert.Equal(secret, found.GetProperty("mentionsSecret").GetBoolean());
    }

    [Fact]
    public async Task ComparingUsesTheModelAndStoresNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var existing = await AddAsync(factory, "Rear axle nut is 98 Nm");

        using var response = await client.PostAsJsonAsync("/api/memories/compare",
            new { model = "test-model", content = "Rear axle nut is 88 Nm" }, ct);
        var report = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        var comparison = Assert.Single(report.GetProperty("comparisons").EnumerateArray());
        Assert.Equal(existing.Id, comparison.GetProperty("memoryId").GetGuid());
        Assert.Equal("duplicate", comparison.GetProperty("relationship").GetString());
        Assert.Equal(1, factory.Provider.ChatCalls);

        using var scope = factory.Services.CreateScope();
        var candidates = scope.ServiceProvider.GetRequiredService<IMemoryCandidateStore>();
        Assert.Empty(await candidates.ListAsync("local", null, cancellationToken: ct));
        Assert.Single(await scope.ServiceProvider.GetRequiredService<IMemoryStore>().GetAllAsync("local", ct));
    }

    [Theory]
    [InlineData("similar")]
    [InlineData("compare")]
    public async Task RejectsEmptyText(string route)
    {
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync($"/api/memories/{route}", new { content = " " },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ComparingIsNotAvailableWithoutModels()
    {
        using var factory = new FoxMemApiFactory(resolutionEnabled: false);
        using var client = factory.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync("/api/memories/compare", new { content = "Tea" },
            TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
    }

    private static async Task<Memory> AddAsync(FoxMemApiFactory factory, string content, bool expired = false)
    {
        var memory = new Memory
        {
            UserId = "local",
            Content = content,
            Type = MemoryType.Semantic,
            ExpiresAt = expired ? DateTimeOffset.UtcNow.AddDays(-1) : null
        };
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMemoryStore>()
            .UpsertAsync(memory, TestContext.Current.CancellationToken);
        return memory;
    }
}
