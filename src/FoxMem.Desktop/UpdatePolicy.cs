namespace FoxMem.Desktop;

internal static class UpdatePolicy
{
    public const string Repository = "https://github.com/OrangeFoxFoundry/FoxMem";
    public const string Package = "OrangeFoxFoundry.FoxMem";

    public static bool Accept(string installed, string candidate, string? package, string? file, string? hash)
    {
        return Version.TryParse(installed, out var current)
            && Version.TryParse(candidate, out var next)
            && next > current
            && next.Build >= 0 && next.Revision == -1
            && next.ToString() == candidate
            && package == Package
            && file == $"{Package}-{candidate}-full.nupkg"
            && hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    }
}
