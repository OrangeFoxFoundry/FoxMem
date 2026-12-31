using FoxMem.Web.Components;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents()
    // The 32 KB default drops the connection when a long memory uses a non-Latin script.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 128 * 1024);

var apiKey = builder.Configuration["FoxMemWeb:ApiKey"] ?? builder.Configuration["EngramWeb:ApiKey"];

if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 32)
{
    throw new InvalidOperationException("Set FoxMemWeb__ApiKey to your existing FoxMem API key.");
}

var launcherKey = builder.Configuration["FoxMemWeb:LauncherKey"];

if (string.IsNullOrWhiteSpace(launcherKey) || launcherKey.Length < 32)
{
    throw new InvalidOperationException("Start FoxMem with its launcher, which sets FoxMemWeb__LauncherKey.");
}

// The launcher gives this to the web app and the API alike. It lets the API tell the web app's requests, which may
// spend money on online models, apart from any other process that happens to hold the API key.
var webKey = builder.Configuration["FoxMemWeb:WebKey"];

if (string.IsNullOrWhiteSpace(webKey) || webKey.Length < 32)
{
    throw new InvalidOperationException("Start FoxMem with its launcher, which sets FoxMemWeb__WebKey.");
}

// One instance holds this run's sign-in secrets. The middleware, the components and the backup download all share it.
builder.Services.AddSingleton(new BrowserSignIn(launcherKey, TimeProvider.System));

void AddApiClient<TClient>(TimeSpan timeout) where TClient : class
{
    builder.Services.AddHttpClient<TClient>(client =>
    {
        client.BaseAddress = new Uri("http://127.0.0.1:5000/");
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        client.DefaultRequestHeaders.Add("X-FoxMem-Web", webKey);
        client.Timeout = timeout;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    });
}

AddApiClient<FoxMemApiClient>(TimeSpan.FromSeconds(15));
AddApiClient<ChatApiClient>(TimeSpan.FromMinutes(10));
// The first suggestion can wait for a model to load.
AddApiClient<MemoryCategoryApiClient>(TimeSpan.FromMinutes(5));
AddApiClient<ModelApiClient>(TimeSpan.FromMinutes(4));
AddApiClient<CandidateReviewApiClient>(TimeSpan.FromSeconds(45));
AddApiClient<OnlineApiClient>(TimeSpan.FromSeconds(15));
AddApiClient<BackupApiClient>(TimeSpan.FromMinutes(10));

builder.Services.AddTransient<DashboardViewModel>();
builder.Services.AddTransient<ChatViewModel>();
builder.Services.AddTransient<CandidateReviewViewModel>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.Use(async (context, next) =>
{
    if (context.Request.Host.Host != "127.0.0.1")
    {
        context.Response.StatusCode = 400;
        return;
    }

    var origin = context.Request.Headers["Origin"].ToString();

    if (!string.IsNullOrEmpty(origin) && origin != "http://127.0.0.1:5001")
    {
        context.Response.StatusCode = 403;
        return;
    }

    await next(context);
});

// This must stay ahead of everything that serves pages, files or Blazor's live connection.
app.Use(app.Services.GetRequiredService<BrowserSignIn>().HandleAsync);

app.UseAntiforgery();

app.MapStaticAssets();

app.MapGet("/backup/file", async (HttpContext context, BackupApiClient api, BrowserSignIn signIn,
    CancellationToken ct) =>
{
    // A leaked cookie is not enough. The download needs a one-time ticket that only the signed-in app can obtain,
    // so another port that replays the cookie cannot pull the whole database.
    if (!signIn.UseDownloadTicket(context.Request.Query["ticket"]))
    {
        return Results.StatusCode(403);
    }

    // Other websites must not be able to start a download of private data.
    if (context.Request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "none" or "same-origin"))
    {
        return Results.StatusCode(403);
    }

    var response = await api.DownloadAsync(ct);
    context.Response.RegisterForDispose(response);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Stream(await response.Content.ReadAsStreamAsync(ct), "application/octet-stream",
        $"FoxMem backup {DateTime.Now:yyyy-MM-dd}.foxmem");
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// The desktop launcher owns the input pipe. It closes on exit, including a launcher crash.
if (Environment.GetEnvironmentVariable("FOXMEM_DESKTOP_PIPE") == "1" && Console.IsInputRedirected)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        _ = Task.Run(() =>
        {
            Console.ReadLine();
            app.Lifetime.StopApplication();
        });
    });
}

app.Run("http://127.0.0.1:5001");
