using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Xunit;

namespace FoxMem.Tests.Application;

public sealed class RerankingMemoryRetrieverTests
{
    private static MemorySearchResult CreateResult(
        string subject,
        string content)
    {
        return new MemorySearchResult(
            new Memory
            {
                UserId = "local",
                Subject = subject,
                Content = content,
                Type = MemoryType.Semantic
            },
            0.016);
    }

    [Fact]
    public async Task SearchAsync_FiltersIrrelevantMemories()
    {
        var ct = TestContext.Current.CancellationToken;

        var motorcycle = CreateResult(
            "vehicles.motorcycle",
            "User owns a Honda CB500X.");

        var gpu = CreateResult(
            "computer.gpu",
            "User owns an AMD graphics card.");

        var inner = new StubRetriever([motorcycle, gpu]);

        var reranker = new StubReranker(
            _ => [motorcycle]);

        var retriever = new RerankingMemoryRetriever(
            inner, reranker);

        var results = await retriever.SearchAsync(
            "local", "What motorbike do I own?", 5, ct);

        Assert.Single(results);
        Assert.Equal(motorcycle.Memory.Id, results[0].Memory.Id);
    }

    [Fact]
    public async Task SearchAsync_SkipsRerankerWhenEmpty()
    {
        var ct = TestContext.Current.CancellationToken;

        var reranker = new StubReranker(_ => []);

        var retriever = new RerankingMemoryRetriever(
            new StubRetriever([]),
            reranker);

        var results = await retriever.SearchAsync(
            "local", "Unknown information", 5, ct);

        Assert.Empty(results);
        Assert.Equal(0, reranker.Calls);
    }

    [Fact]
    public async Task SearchAsync_EvaluatesSingleCandidate()
    {
        var ct = TestContext.Current.CancellationToken;

        var gpu = CreateResult(
            "computer.gpu",
            "User owns an AMD graphics card.");

        var reranker = new StubReranker(_ => []);

        var retriever = new RerankingMemoryRetriever(
            new StubRetriever([gpu]),
            reranker);

        var results = await retriever.SearchAsync(
            "local", "Do I own a 3D printer?", 5, ct);

        Assert.Empty(results);
        Assert.Equal(1, reranker.Calls);
    }

    [Fact]
    public async Task SearchAsync_FailsClosedOnProviderError()
    {
        var ct = TestContext.Current.CancellationToken;

        var memory = CreateResult(
            "preferences.editor",
            "User prefers Neovim.");

        var reranker = new StubReranker(
            _ => throw new HttpRequestException());

        Exception? reported = null;

        var retriever = new RerankingMemoryRetriever(
            new StubRetriever([memory]),
            reranker,
            exception => reported = exception);

        var results = await retriever.SearchAsync(
            "local", "What IDE do I prefer?", 5, ct);

        Assert.Empty(results);
        Assert.IsType<HttpRequestException>(reported);
    }

    [Fact]
    public async Task SearchAsync_AppliesLimitAfterReranking()
    {
        var ct = TestContext.Current.CancellationToken;

        var first = CreateResult("test.first", "First fact");
        var second = CreateResult("test.second", "Second fact");

        var retriever = new RerankingMemoryRetriever(
            new StubRetriever([first, second]),
            new StubReranker(results => results));

        var results = await retriever.SearchAsync(
            "local", "Facts", 1, ct);

        Assert.Single(results);
        Assert.Equal(first.Memory.Id, results[0].Memory.Id);
    }

    private sealed class StubRetriever(
        IReadOnlyList<MemorySearchResult> results)
        : IMemoryRetriever
    {
        public Task<IReadOnlyList<MemorySearchResult>> SearchAsync(
            string userId,
            string query,
            int limit = 10,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MemorySearchResult>>(
                results.Take(limit).ToArray());
        }
    }

    private sealed class StubReranker(
        Func<IReadOnlyList<MemorySearchResult>,
            IReadOnlyList<MemorySearchResult>> select)
        : IMemoryReranker
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<MemorySearchResult>> RerankAsync(
            string query,
            IReadOnlyList<MemorySearchResult> candidates,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(select(candidates));
        }
    }
}
