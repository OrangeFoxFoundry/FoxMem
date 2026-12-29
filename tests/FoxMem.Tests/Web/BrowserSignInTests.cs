using System.Net;
using FoxMem.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace FoxMem.Tests.Web;

public sealed class BrowserSignInTests : IAsyncLifetime
{
    private const string LauncherKey = "launcher-key-for-tests-not-for-production";

    private readonly TestClock _clock = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private BrowserSignIn _signIn = null!;

    public async ValueTask InitializeAsync()
    {
        _app = await StartAsync();
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/chat")]
    [InlineData("/app.css")]
    [InlineData("/backup/file")]
    [InlineData("/_blazor")]
    [InlineData("/_blazor/negotiate")]
    [InlineData("/health/other")]
    [InlineData("/sign-in")]
    [InlineData("/sign-in?token=")]
    [InlineData("/sign-in?token=unknown")]
    [InlineData("/sign-in/other")]
    public async Task RefusesBrowsersThatAreNotSignedIn(string path)
    {
        using var get = await _client.GetAsync(path, TestContext.Current.CancellationToken);
        using var post = await _client.PostAsync(path, null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.False(get.Headers.Contains("Set-Cookie"));
        var body = await get.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Open FoxMem from its launcher", body);
        Assert.DoesNotContain("private", body);
    }

    [Fact]
    public async Task HealthNeedsNoSignIn()
    {
        using var response = await _client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OnlyTheLauncherCanCreateLinks()
    {
        using var missing = await RequestLinkAsync(null);
        using var wrong = await RequestLinkAsync("wrong-key");
        using var get = new HttpRequestMessage(HttpMethod.Get, "/sign-in/link");
        get.Headers.Add(BrowserSignIn.LauncherHeader, LauncherKey);
        using var wrongMethod = await _client.SendAsync(get, TestContext.Current.CancellationToken);

        Assert.All([missing, wrong, wrongMethod],
            response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
    }

    [Fact]
    public async Task ALinkSignsTheBrowserInAndOpensItsPage()
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await OpenAsync(await CreateLinkAsync("setup"));

        // The link returns a small page that stores the session token for this origin, then opens the target page.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var header = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", header);
        Assert.Contains("samesite=lax", header);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("localStorage.setItem(\"foxmem.session\"", body);
        Assert.Contains("location.replace(\"/setup\")", body);

        using var page = await OpenAsync("/backup/file", Cookie(response));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("private", await page.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task ALinkWorksOnce()
    {
        var link = await CreateLinkAsync();
        using var first = await OpenAsync(link);
        using var second = await OpenAsync(link);
        using var signedIn = await OpenAsync(link, Cookie(first));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        // The browser that used it can still go back to it, but only a redirect, never the token again.
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
        Assert.DoesNotContain("foxmem.session",
            await signedIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OnlyAGenuineLinkHandsOutTheSessionToken()
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await OpenAsync(await CreateLinkAsync());
        var token = ExtractSessionToken(await response.Content.ReadAsStringAsync(ct));

        Assert.True(_signIn.ValidateSession(token));
        Assert.False(_signIn.ValidateSession("not-the-session-token"));
        Assert.False(_signIn.ValidateSession(null));
    }

    [Fact]
    public void ADownloadTicketWorksOnceBeforeItExpires()
    {
        var ticket = _signIn.IssueDownloadTicket();

        Assert.False(_signIn.UseDownloadTicket(null));
        Assert.False(_signIn.UseDownloadTicket(""));
        Assert.False(_signIn.UseDownloadTicket("not-a-ticket"));
        Assert.True(_signIn.UseDownloadTicket(ticket));
        // It only works once.
        Assert.False(_signIn.UseDownloadTicket(ticket));

        var expiring = _signIn.IssueDownloadTicket();
        _clock.Now += BrowserSignIn.DownloadTicketLifetime + TimeSpan.FromSeconds(1);
        Assert.False(_signIn.UseDownloadTicket(expiring));
    }

    [Fact]
    public async Task ALinkExpires()
    {
        var link = await CreateLinkAsync();
        _clock.Now += BrowserSignIn.LinkLifetime;

        using var response = await OpenAsync(link);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CheckingALinkDoesNotUseIt()
    {
        var link = await CreateLinkAsync();
        using var head = new HttpRequestMessage(HttpMethod.Head, link);
        using var check = await _client.SendAsync(head, TestContext.Current.CancellationToken);
        using var response = await OpenAsync(link);

        Assert.Equal(HttpStatusCode.Unauthorized, check.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RestartingFoxMemEndsEverySignIn()
    {
        using var signIn = await OpenAsync(await CreateLinkAsync());
        await using var restarted = await StartAsync();
        using var client = restarted.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", Cookie(signIn));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        _signIn = new BrowserSignIn(LauncherKey, _clock);
        app.Use(_signIn.HandleAsync);
        app.Run(context => context.Response.WriteAsync("private"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private async Task<HttpResponseMessage> RequestLinkAsync(string? key, string page = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/sign-in/link?page=" + page);
        if (key != null)
        {
            request.Headers.Add(BrowserSignIn.LauncherHeader, key);
        }

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<string> CreateLinkAsync(string page = "")
    {
        using var response = await RequestLinkAsync(LauncherKey, page);
        response.EnsureSuccessStatusCode();
        return "/sign-in?token=" + await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> OpenAsync(string path, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie != null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string Cookie(HttpResponseMessage response)
    {
        return Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
    }

    private static string ExtractSessionToken(string body)
    {
        const string marker = "localStorage.setItem(\"foxmem.session\", \"";
        var start = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "The sign-in page did not store a session token.");
        start += marker.Length;
        return body[start..body.IndexOf('"', start)];
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
