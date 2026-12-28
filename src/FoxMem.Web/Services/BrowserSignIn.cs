using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace FoxMem.Web.Services;

/// <summary>
/// Limits the web interface to browsers that opened a link from the launcher. Other accounts on the same computer can
/// reach the port, so every request needs the cookie. Nothing is saved, so closing FoxMem ends every sign-in.
/// </summary>
internal sealed class BrowserSignIn
{
    public const string CookieName = "FoxMem.SignIn";
    public const string LauncherHeader = "X-FoxMem-Launcher-Key";
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);

    private const string SignedOutPage = """
        <!DOCTYPE html>
        <html lang="en-GB">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Open FoxMem from its launcher</title>
            <style>
                body { margin: 0; min-height: 100vh; display: grid; place-content: center; padding: 24px;
                    background: #0c111b; color: #e6edf5; font: 16px/1.6 Inter, "Segoe UI", system-ui, sans-serif; }
                main { max-width: 32rem; }
                h1 { margin: 0 0 12px; font-size: 26px; line-height: 1.25; }
                p { margin: 0 0 12px; color: #94a3b8; }
                strong { color: #e6edf5; }
            </style>
        </head>
        <body>
            <main>
                <h1>Open FoxMem from its launcher</h1>
                <p>This browser is not signed in. Sign-in ends when FoxMem closes, and each link works once.</p>
                <p>Select <strong>Open FoxMem</strong> in the FoxMem window. If you started FoxMem from a terminal,
                    press <strong>O</strong> there.</p>
            </main>
        </body>
        </html>
        """;

    private readonly TimeProvider _time;
    private readonly byte[] _launcherKeyHash;
    private readonly string _cookie = RandomNumberGenerator.GetHexString(64);
    private readonly byte[] _cookieHash;
    private readonly ConcurrentDictionary<string, Link> _links = new();

    public BrowserSignIn(string launcherKey, TimeProvider time)
    {
        _time = time;
        _launcherKeyHash = Hash(launcherKey);
        _cookieHash = Hash(_cookie);
    }

    public async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;

        if (request.Path == "/health")
        {
            return;
        }

        if (request.Path == "/sign-in/link")
        {
            await CreateLinkAsync(context);
            return;
        }

        var signedIn = Matches(request.Cookies[CookieName], _cookieHash);

        if (request.Path == "/sign-in" && HttpMethods.IsGet(request.Method))
        {
            var page = UseLink(request.Query["token"].ToString());

            // Going back to a used link should not lock out a browser that is already signed in.
            if (page != null || signedIn)
            {
                SignIn(context.Response, page ?? "/");
                return;
            }
        }

        if (!signedIn)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync(SignedOutPage);
            return;
        }

        await next(context);
    }

    private async Task CreateLinkAsync(HttpContext context)
    {
        var request = context.Request;

        if (!HttpMethods.IsPost(request.Method) || !Matches(request.Headers[LauncherHeader], _launcherKeyHash))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var now = _time.GetUtcNow();

        foreach (var (old, link) in _links)
        {
            if (link.Expires <= now)
            {
                _links.TryRemove(old, out _);
            }
        }

        var token = RandomNumberGenerator.GetHexString(32);
        // The page stays here rather than in the link, so nobody can craft a link that redirects elsewhere.
        _links[token] = new Link("/" + request.Query["page"], now + LinkLifetime);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(token);
    }

    private string? UseLink(string token)
    {
        return _links.TryRemove(token, out var link) && link.Expires > _time.GetUtcNow() ? link.Page : null;
    }

    private void SignIn(HttpResponse response, string page)
    {
        response.Cookies.Append(CookieName, _cookie, new CookieOptions
        {
            HttpOnly = true,
            // Strict would sign the user out whenever they follow a link to FoxMem from another website.
            SameSite = SameSiteMode.Lax,
            // Keeps bookmarks working after the browser closes. The value stops working when FoxMem closes.
            MaxAge = TimeSpan.FromDays(30)
        });
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Redirect(page);
    }

    private static bool Matches(string? supplied, byte[] expectedHash)
    {
        return CryptographicOperations.FixedTimeEquals(Hash(supplied ?? ""), expectedHash);
    }

    private static byte[] Hash(string value)
    {
        return SHA256.HashData(Encoding.UTF8.GetBytes(value));
    }

    private sealed record Link(string Page, DateTimeOffset Expires);
}
