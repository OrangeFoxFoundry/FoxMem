using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Tests.Application;

public sealed class StrictMemoryRetrieverTests
{
    [Fact]
    public async Task NeedsACloseMeaningOrASharedWordAsWell()
    {
        var close = Create("close", 0.66);
        var shared = Create("shared", 0.60);
        var loose = Create("loose", 0.65);
        var tooFar = Create("too far", 0.59);
        // Search returns this one for a shared word alone, which says very little.
        var wordOnly = Create("word only", 9);

        var results = await new StrictMemoryRetriever(new StubRetriever([wordOnly, tooFar, shared]),
            new StubRetriever([close, loose, shared, tooFar]))
            .SearchAsync("local", "question", 5, TestContext.Current.CancellationToken);

        Assert.Equal([close, shared], results);
    }

    [Fact]
    public async Task KeepsToTheLimit()
    {
        var results = await new StrictMemoryRetriever(new StubRetriever([]),
            new StubRetriever([.. Enumerable.Range(0, 9).Select(i => Create($"{i}", 0.9))]))
            .SearchAsync("local", "question", 5, TestContext.Current.CancellationToken);
        Assert.Equal(5, results.Count);
    }

    private static MemorySearchResult Create(string content, double score) =>
        new(new Memory { UserId = "local", Content = content, Type = MemoryType.Semantic }, score);

    internal sealed class StubRetriever(IReadOnlyList<MemorySearchResult> results) : IMemoryRetriever
    {
        public Task<IReadOnlyList<MemorySearchResult>> SearchAsync(string userId, string query, int limit = 10,
            CancellationToken cancellationToken = default) => Task.FromResult(results);
    }
}
