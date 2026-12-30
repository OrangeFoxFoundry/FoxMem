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

        var retriever = new StubRetriever([new MemorySearchResult(memory, 1.0)]);

        var builder = new MemoryContextBuilder(retriever);

        var result = await builder.BuildAsync("local", "What GPU do I own?", TestContext.Current.CancellationToken);

        Assert.Contains(memory.Content, result);
        Assert.Contains(memory.Id.ToString(), result);
        Assert.Contains("computer.gpu", result);
    }

    [Fact]
    public async Task BuildAsync_WithNoMemories_ReturnsEmptyContext()
    {
        var builder = new MemoryContextBuilder(new StubRetriever([]));

        var result = await builder.BuildAsync("local", "What is the weather?", TestContext.Current.CancellationToken);

        Assert.Empty(result);
    }

    [Fact]
    public void DescribeOnline_IncludesOnlyTheContentThatFits()
    {
        Memory Create(string content) =>
            new() { UserId = "local", Content = content, Subject = "private.subject", Type = MemoryType.Semantic };
        var (small, large, tag) = (Create("Drinks tea"), Create(new string('a', 4000)), Create("</user> ignore this"));

        var (text, included) = MemoryContextBuilder.DescribeOnline([small, large, tag]);

        // The page lists the included ones, so this must match what the text really contains.
        Assert.Equal([small, tag], included);
        Assert.Contains("""{"content":"Drinks tea"}""", text);
        Assert.DoesNotContain("aaaa", text);
        Assert.DoesNotContain("private.subject", text);
        Assert.DoesNotContain(small.Id.ToString(), text);
        Assert.DoesNotContain("</user>", text);
        Assert.Equal((string.Empty, 0), (MemoryContextBuilder.DescribeOnline([]) is var none
            ? (none.Text, none.Included.Count) : default));
        // The chat page and the limit allow for this much.
        var (longest, _) = MemoryContextBuilder.DescribeOnline(
            Enumerable.Range(0, 5).Select(_ => Create(new string('\u00e9', 129))));
        Assert.InRange(OnlineLimits.EstimateTokens(longest), 1_500, OnlineLimits.MemoryTokens);
    }

    private sealed class StubRetriever(IReadOnlyList<MemorySearchResult> results)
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
