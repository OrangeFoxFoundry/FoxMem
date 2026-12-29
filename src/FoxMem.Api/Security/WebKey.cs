using System.Security.Cryptography;
using System.Text;

namespace FoxMem.Api.Security;

/// <summary>
/// A per-run secret that only the FoxMem web app is given. Requests that spend money on online models, or change the
/// online settings, must carry it in the <see cref="HeaderName"/> header. The API key alone is not enough, so a local
/// process that holds the API key cannot spend the user's money or flip a provider on without the web app's secret.
/// </summary>
public sealed class WebKey
{
    public const string HeaderName = "X-FoxMem-Web";

    private readonly byte[]? _expected;

    public WebKey(string? key) =>
        _expected = string.IsNullOrEmpty(key) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(key));

    /// <summary>Returns true only when the request carries the configured web key. Fails closed when none is set.</summary>
    public bool Matches(HttpContext context)
    {
        if (_expected is null)
        {
            return false;
        }

        var presented = context.Request.Headers[HeaderName].ToString();
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(presented));

        return CryptographicOperations.FixedTimeEquals(actual, _expected);
    }
}
