using FoxMem.Web.Components;
using FoxMem.Web.Services;
using FoxMem.Web.ViewModels;

var builder = WebApplication.CreateBuilder(args);

// Blazor services
builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();

// API configuration
var apiKey = builder.Configuration["FoxMemWeb:ApiKey"] ?? builder.Configuration["EngramWeb:ApiKey"];

if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 32)
{
    throw new InvalidOperationException(
        "Set FoxMemWeb__ApiKey to your existing FoxMem API key.");
}

// API client
builder.Services
    .AddHttpClient<IFoxMemApiClient, FoxMemApiClient>(client =>
    {
        client.BaseAddress =
            new Uri("http://127.0.0.1:5000/");

        client.DefaultRequestHeaders.Add(
            "X-Api-Key",
            apiKey);

        client.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() =>
        new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false
        });

// Dedicated chat client: model generation can exceed the dashboard timeout.
builder.Services
    .AddHttpClient<IChatApiClient, ChatApiClient>(client =>
    {
        client.BaseAddress = new Uri("http://127.0.0.1:5000/");
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        client.Timeout = TimeSpan.FromMinutes(10);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    });

// Candidate comparison has a 30-second API deadline; allow enough time for it.
builder.Services
    .AddHttpClient<ICandidateReviewApiClient, CandidateReviewApiClient>(client =>
    {
        client.BaseAddress = new Uri("http://127.0.0.1:5000/");
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        client.Timeout = TimeSpan.FromSeconds(45);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    });

// ViewModels
builder.Services.AddTransient<DashboardViewModel>();
builder.Services.AddTransient<ChatViewModel>();
builder.Services.AddTransient<CandidateReviewViewModel>();

var app = builder.Build();

// Exception handling
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(
        "/Error",
        createScopeForErrors: true);
}

// Restrict access to the local management interface
app.Use(async (context, next) =>
{
    if (context.Request.Host.Host != "127.0.0.1")
    {
        context.Response.StatusCode = 400;
        return;
    }

    var origin = context.Request.Headers["Origin"].ToString();

    if (!string.IsNullOrEmpty(origin) &&
        origin != "http://127.0.0.1:5001")
    {
        context.Response.StatusCode = 403;
        return;
    }

    await next(context);
});

app.UseAntiforgery();

app.MapStaticAssets();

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
