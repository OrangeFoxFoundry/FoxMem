using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoxMem.Core.Models;
using FoxMem.Providers.Abstractions;
using FoxMem.Providers.OpenAI;
using Xunit;

namespace FoxMem.Tests.Providers;

public sealed class OpenAiMemoryRerankerTests
{
    private static MemorySearchResult CreateCandidate()
    {
        return new MemorySearchResult(
            new Memory
            {
                UserId = "local",
                Subject = "preferences.editor",
                Content = "User prefers Neovim.",
                Type = MemoryType.Semantic
            },
            0.016);
    }

    [Fact]
    public async Task RerankAsync_SelectsKnownMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        var content = JsonSerializer.Serialize(new
        {
            relevantIds = new[] { candidate.Memory.Id }
        });

        var provider = new StubProvider(content);

        var reranker = new OpenAiMemoryReranker(
            provider,
            new MemoryRerankerOptions("test-model", false));

        var results = await reranker.RerankAsync(
            "What IDE do I prefer?", [candidate], ct);

        Assert.Single(results);

        Assert.Equal(
            candidate.Memory.Id,
            results[0].Memory.Id);

        Assert.NotNull(provider.Request);

        Assert.False(
            provider.Request["chat_template_kwargs"]!
                ["enable_thinking"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("invalid")]
    [InlineData("truncated")]
    public async Task RerankAsync_RejectsInvalidResponse(
        string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        var candidate = CreateCandidate();

        var content = scenario switch
        {
            "unknown" => JsonSerializer.Serialize(new
            {
                relevantIds = new[] { Guid.NewGuid() }
            }),

            "invalid" => """{"relevantIds":"invalid"}""",

            _ => """{"relevantIds":[]}"""
        };

        var provider = new StubProvider(
            content,
            scenario == "truncated" ? "length" : "stop");

        var reranker = new OpenAiMemoryReranker(
            provider,
            new MemoryRerankerOptions("test-model", false));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => reranker.RerankAsync(
                "Test query", [candidate], ct));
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
