using System.Globalization;

namespace FoxMem.Web.Contracts;

/// <summary>Writes estimated costs, which are often far less than a cent.</summary>
public static class Money
{
    public static string Describe(decimal dollars) => dollars switch
    {
        0 => "$0.00",
        < 0.0001m => "less than $0.0001",
        < 0.01m => "about " + dollars.ToString("$0.0000", CultureInfo.InvariantCulture),
        _ => "about " + dollars.ToString("$#,0.00", CultureInfo.InvariantCulture)
    };
}
