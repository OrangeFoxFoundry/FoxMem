using FoxMem.ModelManagement;

namespace FoxMem.Api.Endpoints;

public static class ModelEndpoints
{
    public static void MapModelEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/models").AddEndpointFilter(HandleErrorAsync);
        group.MapGet("", (ModelDownloads downloads, ModelRuntime runtime) => runtime.Status(downloads));

        group.MapGet("/hardware", (ModelRuntime runtime, CancellationToken ct) => runtime.HardwareAsync(ct));
        group.MapPost("/import", (ModelImport request, ModelLibrary library) => library.Import(request.Path));
        group.MapPut("/options", (ModelOptions options, ModelLibrary library) => library.Configure(options));
        group.MapPut("/folder", (ModelFolder request, ModelDownloads downloads) => downloads.SetFolder(request.Path));

        group.MapPost("/load", async (ModelSelection request, ModelRuntime runtime, IHostApplicationLifetime host) =>
        {
            if (string.IsNullOrWhiteSpace(request.Id))
            {
                throw new InvalidDataException("Select a chat model.");
            }
            using var lease = await runtime.AcquireAsync(request.Id, host.ApplicationStopping);
        });
        group.MapPost("/unload", (ModelSelection request, ModelRuntime runtime, CancellationToken ct) =>
            runtime.UnloadAsync(request.Id, false, ct));
        group.MapPost("/remove", (ModelSelection request, ModelRuntime runtime, CancellationToken ct) =>
            runtime.UnloadAsync(request.Id, true, ct));

        group.MapPost("/download", (ModelSelection request, ModelDownloads downloads) => downloads.Start(request.Id));
        group.MapPost("/pause", (ModelSelection request, ModelDownloads downloads) =>
            downloads.StopAsync(request.Id, false));
        group.MapPost("/cancel", (ModelSelection request, ModelDownloads downloads) =>
            downloads.StopAsync(request.Id, true));
    }

    private static async ValueTask<object?> HandleErrorAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        try
        {
            return await next(invocation);
        }
        catch (InvalidDataException ex)
        {
            return Results.Problem(ex.Message, statusCode: 422);
        }
        catch (OperationCanceledException) when (!invocation.HttpContext.RequestAborted.IsCancellationRequested)
        {
            return Results.Problem("Loading timed out. Try a smaller model or reduce the context size.", statusCode: 504);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or TimeoutException or System.Text.Json.JsonException)
        {
            return Results.Problem("Check the file location, permissions and llama-server settings.", statusCode: 400);
        }
    }
}
