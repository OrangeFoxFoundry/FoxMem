using FoxMem.Api.BackgroundServices;
using FoxMem.Storage.Sqlite;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace FoxMem.Api.Endpoints;

public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/backup").AddEndpointFilter(HandleErrorAsync);
        group.MapGet("", (SqliteBackup backup) => backup.GetStatus());
        group.MapGet("/file", (SqliteBackup backup) => Results.Stream(backup.Create(), "application/octet-stream"));

        // The 30 MB default is too small for a long chat history.
        group.MapPost("/uploads", (HttpRequest request, SqliteBackup backup, CancellationToken ct) =>
            backup.UploadAsync(request.Body, ct)).WithMetadata(new DisableRequestSizeLimitAttribute());
        group.MapDelete("/uploads/{id:guid}", (Guid id, SqliteBackup backup) => backup.Discard(id));

        group.MapPost("/uploads/{id:guid}/restore", (Guid id, SqliteBackup backup, MemoryLearningQueue learning) =>
            Finish(backup.Restore(id), learning, "This backup is no longer ready. Choose the file again."));
        group.MapPost("/undo", (SqliteBackup backup, MemoryLearningQueue learning) =>
            Finish(backup.Undo(), learning, "There is no restore to undo."));
        return app;
    }

    private static IResult Finish(bool restored, MemoryLearningQueue learning, string error)
    {
        if (!restored)
        {
            return Results.Problem(error, statusCode: 404);
        }

        learning.DiscardJobs();
        return Results.NoContent();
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            invocation.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("FoxMem.Backup")
                .LogWarning("Backup or restore failed: {ExceptionType}", ex.GetType().Name);
            return Results.Problem("FoxMem could not finish, so your data has not changed. " +
                "Check that the disk has free space, then try again.", statusCode: 500);
        }
    }
}
