using FoxMem.Application.Memory;
using FoxMem.Core.Models;

namespace FoxMem.Tests.Application;

public sealed class MemoryCategoryPolicyTests
{
    [Fact]
    public void SmallSlipsArePutRight()
    {
        var categories = MemoryCategoryPolicy.Create(" Equipment.3D-printer parts ", "Semantic",
            ["Prusa", " prusa ", null, "", "3D printing", "4", "5", "6", "7", "8", "9"])!;

        Assert.Equal("equipment.3d_printer_parts", categories.Subject);
        Assert.Equal(MemoryType.Semantic, categories.Type);
        Assert.Equal(["prusa", "3d printing", "4", "5", "6", "7", "8", "9"], categories.Tags);
    }

    [Theory]
    [InlineData(null, "semantic", "tag")]
    [InlineData("oneword", "semantic", "tag")]
    [InlineData("a..b", "semantic", "tag")]
    [InlineData("a.b; drop", "semantic", "tag")]
    [InlineData("a.b", "fact", "tag")]
    [InlineData("a.b", "0", "tag")]
    [InlineData("a.b", null, "tag")]
    [InlineData("a.b", "semantic", " ")]
    [InlineData("a.b", "semantic", "wifi password")]
    [InlineData("logins.api_key", "semantic", "tag")]
    public void UnusableSuggestionsAreRefused(string? subject, string? type, string tag) =>
        Assert.Null(MemoryCategoryPolicy.Create(subject, type, [tag]));
}
