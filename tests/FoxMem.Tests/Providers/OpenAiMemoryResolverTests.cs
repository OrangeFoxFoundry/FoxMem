using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Core.Models;
using FoxMem.Providers.Abstractions;
using FoxMem.Providers.OpenAI;
using Xunit;

namespace FoxMem.Tests.Providers;

public sealed class OpenAiMemoryResolverTests
{
    private static Memory CreateExisting()
    {
        return new Memory
        {
            UserId = "local",
            Subject = "preferences.editor",
            Content = "User prefers using Neovim.",
            Type = MemoryType.Semantic
        };
    }

    private static StoredMemoryCandidate CreateCandidate(
        string userId = "local")
    {
        return new StoredMemoryCandidate(
            Id: Guid.NewGuid(),
            UserId: userId,
            Subject: "preferences.editor",
            Content: "Neovim is the user's preferred IDE.",
            Type: "semantic",
            Tags: ["programming", "neovim", "ide"],
            Evidence: "Neovim is my preferred IDE.",
            Importance: 0.8,
            Status: CandidateStatus.Pending,
            CreatedAt: DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData("duplicate", MemoryRelationship.Duplicate)]
    [InlineData("additional", MemoryRelationship.Additional)]
    [InlineData("conflict", MemoryRelationship.Conflict)]
    [InlineData("unrelated", MemoryRelationship.Unrelated)]
    [InlineData("uncertain", MemoryRelationship.Uncertain)]
    public async Task ResolveAsync_MapsValidRelationships(
        string relationship,
        MemoryRelationship expected)
    {
        var ct = TestContext.Current.CancellationToken;

        var existing = CreateExisting();
        var candidate = CreateCandidate();

        var provider = new StubProvider(
            JsonSerializer.Serialize(new
            {
                relationship
            }));

        var resolver = new OpenAiMemoryResolver(
            provider,
            new MemoryResolverOptions("test-model", false));

        var result = await resolver.ResolveAsync(
            existing,
            candidate,
            ct);

        Assert.Equal(expected, result.Relationship);
        Assert.Equal(existing.Id, result.ExistingMemoryId);
        Assert.Equal(candidate.Id, result.CandidateId);

        Assert.NotNull(provider.Request);

        Assert.False(
            provider.Request["chat_template_kwargs"]!
                ["enable_thinking"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("""{"relationship":"delete"}""", "stop")]
    [InlineData("""{"relationship":"1"}""", "stop")]
    [InlineData("""{"relationship":null}""", "stop")]
    [InlineData("""{"relationship":"duplicate"}""", "length")]
    public async Task ResolveAsync_RejectsInvalidResponses(
        string content,
        string finishReason)
    {
        var ct = TestContext.Current.CancellationToken;

        var provider = new StubProvider(
            content,
            finishReason);

        var resolver = new OpenAiMemoryResolver(
            provider,
            new MemoryResolverOptions("test-model", false));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => resolver.ResolveAsync(
                CreateExisting(),
                CreateCandidate(),
                ct));
    }

    [Fact]
    public async Task ResolveAsync_PreventsCrossUserComparison()
    {
        var ct = TestContext.Current.CancellationToken;

        var provider = new StubProvider(
            """{"relationship":"duplicate"}""");

        var resolver = new OpenAiMemoryResolver(
            provider,
            new MemoryResolverOptions("test-model", false));

        await Assert.ThrowsAsync<ArgumentException>(
            () => resolver.ResolveAsync(
                CreateExisting(),
                CreateCandidate("another-user"),
                ct));

        Assert.Null(provider.Request);
    }

    private sealed class StubProvider(
        string content,
        string finishReason = "stop") : ILlmProvider
    {
        public JsonObject? Request { get; private set; }

        public Task<HttpResponseMessage> GetModelsAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<HttpResponseMessage> ChatAsync(
            JsonObject request,
            CancellationToken cancellationToken = default)
        {
            Request = request;

            var json = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = finishReason,
                        message = new { content }
                    }
                }
            });

            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        json,
                        Encoding.UTF8,
                        "application/json")
                });
        }
    }
}
