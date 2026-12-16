using FoxMem.Core.Models;
using Xunit;

namespace FoxMem.Tests.Models;

public sealed class MemoryTests
{
    [Fact]
    public void Memory_WithNoExpiry_DoesNotExpire()
    {
        var memory = new Memory
        {
            UserId = "user-1",
            Content = "User prefers C#.",
            Type = MemoryType.Semantic
        };

        Assert.False(memory.IsExpired(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Memory_WithPastExpiry_IsExpired()
    {
        var now = DateTimeOffset.UtcNow;

        var memory = new Memory
        {
            UserId = "user-1",
            Content = "Temporary information",
            Type = MemoryType.Semantic,
            ExpiresAt = now.AddDays(-1)
        };

        Assert.True(memory.IsExpired(now));
    }

    [Fact]
    public void Memory_WithFutureExpiry_IsNotExpired()
    {
        var now = DateTimeOffset.UtcNow;

        var memory = new Memory
        {
            UserId = "user-1",
            Content = "Temporary information",
            Type = MemoryType.Semantic,
            ExpiresAt = now.AddDays(1)
        };

        Assert.False(memory.IsExpired(now));
    }

    [Fact]
    public void NewMemories_HaveUniqueIdentifiers()
    {
        var first = new Memory
        {
            UserId = "user-1",
            Content = "First memory",
            Type = MemoryType.Semantic
        };

        var second = new Memory
        {
            UserId = "user-1",
            Content = "Second memory",
            Type = MemoryType.Semantic
        };

        Assert.NotEqual(first.Id, second.Id);
    }
}
