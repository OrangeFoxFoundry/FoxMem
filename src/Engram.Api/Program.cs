using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engram.Api.DependencyInjection;
using Engram.Api.Endpoints;
using Engram.Core.Models;

var builder = WebApplication.CreateBuilder(args);

// Database configuration
var databasePath =
    builder.Configuration["Engram:DatabasePath"]
    ?? Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "Engram",
        "engram.db");

databasePath = Path.GetFullPath(databasePath);

// API key configuration
var apiKey = builder.Configuration["Engram:ApiKey"];

if (string.IsNullOrWhiteSpace(apiKey) ||
    apiKey.Length < 32)
{
    throw new InvalidOperationException(
        "Engram requires an API key of at least 32 characters.");
}

var expectedKeyHash = SHA256.HashData(
    Encoding.UTF8.GetBytes(apiKey));

// Register Engram services
builder.Services
    .AddEngramStorage(databasePath)
    .AddEngramProviders(builder.Configuration)
    .AddEngramLearning()
    .AddEngramRetrieval(builder.Configuration)
    .AddEngramResolution(builder.Configuration);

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
    Service = "Engram",
    Status = "Healthy"
}));

app.MapMemoryEndpoints();
app.MapGatewayEndpoints();
app.MapChatSessionEndpoints();
app.MapMemoryExtractionEndpoints();
app.MapMemoryCandidateEndpoints();

if (builder.Configuration.GetValue<bool>(
        "Engram:Resolution:Enabled"))
{
    app.MapMemoryResolutionEndpoints();
}

// Start application
app.Logger.LogInformation(
    "Engram database: {DatabasePath}",
    databasePath);

app.Run("http://127.0.0.1:5000");

public partial class Program
{
}