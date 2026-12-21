using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using Xunit;

namespace FoxMem.Tests.Application;

public sealed class MemoryContextBuilderTests
{
    [Fact]
    public async Task BuildAsync_IncludesRelevantMemories()
    {
        var memory = new Memory
        {
            UserId = "local",
            Content = "User owns an NVIDIA GeForce RTX 4070.",
            Subject = "computer.gpu",
            Type = MemoryType.Semantic
        };

        var retriever = new StubRetriever(
            [new MemorySearchResult(memory, 1.0)]);

        var builder = new MemoryContextBuilder(retriever);

        var result = await builder.BuildAsync(
            "local",
            "What GPU do I own?",
            TestContext.Current.CancellationToken);

        Assert.Contains(memory.Content, result);
        Assert.Contains(memory.Id.ToString(), result);
        Assert.Contains("computer.gpu", result);
    }

    [Fact]
    public async Task BuildAsync_WithNoMemories_ReturnsEmptyContext()
    {
        var builder = new MemoryContextBuilder(
            new StubRetriever([]));

        var result = await builder.BuildAsync(
            "local",
            "What is the weather?",
            TestContext.Current.CancellationToken);

        Assert.Empty(result);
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
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(results);
        }
    }
}
