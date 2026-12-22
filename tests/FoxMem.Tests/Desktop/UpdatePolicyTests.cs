using FoxMem.Desktop;

namespace FoxMem.Tests.Desktop;

public sealed class UpdatePolicyTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string FileName = "OrangeFoxFoundry.FoxMem-0.10.0-full.nupkg";

    [Fact]
    public void AcceptsNewerStableVersionInNumericOrder()
    {
        Assert.True(UpdatePolicy.Accept("0.9.0", "0.10.0", UpdatePolicy.Package, FileName, Hash));
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.1.0")]
    [InlineData("0.10.0-rc.1")]
    [InlineData("0.10")]
    [InlineData("0.10.0.1")]
    [InlineData("1.00.1")]
    [InlineData("invalid")]
    public void RejectsOldOrInvalidVersions(string candidate)
    {
        var file = $"{UpdatePolicy.Package}-{candidate}-full.nupkg";
        Assert.False(UpdatePolicy.Accept("0.9.0", candidate, UpdatePolicy.Package, file, Hash));
    }

    [Theory]
    [InlineData("other", FileName, Hash)]
    [InlineData(UpdatePolicy.Package, "../" + FileName, Hash)]
    [InlineData(UpdatePolicy.Package, "OrangeFoxFoundry.FoxMem-0.10.0-delta.nupkg", Hash)]
    [InlineData(UpdatePolicy.Package, FileName, null)]
    [InlineData(UpdatePolicy.Package, FileName, "aa")]
    [InlineData(UpdatePolicy.Package, FileName, "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public void RejectsUnexpectedPackages(string package, string file, string? hash)
    {
        Assert.False(UpdatePolicy.Accept("0.9.0", "0.10.0", package, file, hash));
    }
}
