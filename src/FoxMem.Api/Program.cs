using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxMem.Api.DependencyInjection;
using FoxMem.Api.Endpoints;
using FoxMem.Core.Models;

var builder = WebApplication.CreateBuilder(args);

// Database configuration
var localAppData = Environment.GetFolderPath(
    Environment.SpecialFolder.LocalApplicationData);
var legacyDatabasePath = Path.Combine(localAppData, "Engram", "engram.db");
var defaultDatabasePath = File.Exists(legacyDatabasePath)
    ? legacyDatabasePath
    : Path.Combine(localAppData, "FoxMem", "foxmem.db");

var databasePath =
    builder.Configuration["FoxMem:DatabasePath"]
    ?? builder.Configuration["Engram:DatabasePath"]
    ?? defaultDatabasePath;

databasePath = Path.GetFullPath(databasePath);

// API key configuration
var apiKey = builder.Configuration["FoxMem:ApiKey"] ?? builder.Configuration["Engram:ApiKey"];

if (string.IsNullOrWhiteSpace(apiKey) ||
    apiKey.Length < 32)
{
    throw new InvalidOperationException(
        "FoxMem requires an API key of at least 32 characters.");
}

var expectedKeyHash = SHA256.HashData(
    Encoding.UTF8.GetBytes(apiKey));

// Register FoxMem services
builder.Services
    .AddFoxMemStorage(databasePath)
    .AddFoxMemProviders(builder.Configuration)
    .AddFoxMemLearning()
    .AddFoxMemRetrieval(builder.Configuration)
    .AddFoxMemResolution(builder.Configuration);

// JSON configuration
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(
        new JsonStringEnumConverter<MemoryType>(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
});

var app = builder.Build();

// Authentication
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") ||
        context.Request.Path.StartsWithSegments("/v1"))
    {
        var suppliedKey = context.Request
            .Headers["X-Api-Key"].ToString();

        if (string.IsNullOrWhiteSpace(suppliedKey) &&
            AuthenticationHeaderValue.TryParse(
                context.Request.Headers.Authorization.ToString(),
                out var authorization) &&
            authorization.Scheme.Equals(
                "Bearer",
                StringComparison.OrdinalIgnoreCase))
        {
            suppliedKey =
                authorization.Parameter ?? string.Empty;
        }

        var suppliedKeyHash = SHA256.HashData(
            Encoding.UTF8.GetBytes(suppliedKey));

        if (!CryptographicOperations.FixedTimeEquals(
                expectedKeyHash,
                suppliedKeyHash))
        {
            context.Response.StatusCode =
                StatusCodes.Status401Unauthorized;

            return;
        }
    }

    await next(context);
});

// Endpoints
app.MapGet("/health", () => Results.Ok(new
{
    Service = "FoxMem",
    Status = "Healthy"
}));

app.MapMemoryEndpoints();
app.MapGatewayEndpoints();
app.MapChatSessionEndpoints();
app.MapMemoryExtractionEndpoints();
app.MapMemoryCandidateEndpoints();

if (builder.Configuration.GetValue<bool>(
        "FoxMem:Resolution:Enabled"))
{
    app.MapMemoryResolutionEndpoints();
}

// Start application
app.Logger.LogInformation(
    "FoxMem database: {DatabasePath}",
    databasePath);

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

app.Run("http://127.0.0.1:5000");

public partial class Program
{
}
