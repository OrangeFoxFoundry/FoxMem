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

void AddApiClient<TClient>(TimeSpan timeout) where TClient : class
{
    builder.Services.AddHttpClient<TClient>(client =>
    {
        client.BaseAddress = new Uri("http://127.0.0.1:5000/");
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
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
AddApiClient<ModelApiClient>(TimeSpan.FromMinutes(4));
AddApiClient<CandidateReviewApiClient>(TimeSpan.FromSeconds(45));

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
