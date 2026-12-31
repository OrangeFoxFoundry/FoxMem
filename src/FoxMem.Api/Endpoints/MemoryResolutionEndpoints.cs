using System.Text.Json;
using FoxMem.Api.Contracts;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;
using FoxMem.ModelManagement;

namespace FoxMem.Api.Endpoints;

public static class MemoryResolutionEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapMemoryResolutionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/memory-candidates/{id:guid}/resolve", ResolveAsync);

        app.MapGet("/api/memory-candidates/{id:guid}/resolution", GetResolutionAsync);

        app.MapPost("/api/memories/compare", CompareAsync);

        return app;
    }

    private static async Task<IResult> ResolveAsync(
        Guid id,
        IMemoryCandidateStore candidateStore,
        IMemoryResolutionStore resolutionStore,
        MemoryResolutionService service,
        ILogger<MemoryResolutionService> logger,
        CancellationToken cancellationToken)
    {
        var candidate = await candidateStore.GetAsync(UserId, id, cancellationToken);

        if (candidate is null)
        {
            return Results.NotFound();
        }

        if (candidate.Status != CandidateStatus.Pending)
        {
            return Results.Conflict(new
            {
                error = "Only pending candidates can be resolved."
            });
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            var generatedAt = DateTimeOffset.UtcNow;

            var report = await service.ResolveAsync(candidate, timeout.Token);

            var stored = new StoredMemoryResolution(
                CandidateId: candidate.Id,
                UserId: candidate.UserId,
                Recommendation: report.Recommendation,
                ComparisonLimitReached: report.ComparisonLimitReached,
                GeneratedAt: generatedAt,
                Comparisons: report.Comparisons
                    .Select(comparison =>
                        new StoredMemoryResolutionComparison(comparison.MemoryId, comparison.Relationship))
                    .ToArray());

            var saved = await resolutionStore.SaveAsync(stored, timeout.Token);

            if (!saved)
            {
                return Results.Conflict(new
                {
                    error = "Candidate is no longer pending, or a newer resolution already exists."
                });
            }

            return Results.Ok(new
            {
                candidateId = report.CandidateId,
                recommendation = report.Recommendation,
                comparisonLimitReached = report.ComparisonLimitReached,
                generatedAt,
                compared = report.Comparisons.Count,
                comparisons = report.Comparisons,
                persisted = true
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Memory resolution timed out for {CandidateId}.", id);

            return Results.Problem(
                title: "Memory resolution timed out.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            logger.LogWarning(
                "Memory resolution failed for {CandidateId}: {ExceptionType}.",
                id,
                exception.GetType().Name);

            return Results.Problem(title: "Memory resolution failed.", statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> GetResolutionAsync(
        Guid id,
        IMemoryResolutionStore resolutionStore,
        ILogger<MemoryResolutionService> logger,
        CancellationToken cancellationToken)
    {
        var resolution = await resolutionStore.GetAsync(UserId, id, cancellationToken);

        if (resolution is null)
        {
            logger.LogWarning("No stored resolution found for candidate {CandidateId}", id);

            return Results.NotFound(new
            {
                error = "Stored resolution not found",
                candidateId = id
            });
        }

        return Results.Ok(new
        {
            candidateId = resolution.CandidateId,
            recommendation = resolution.Recommendation,
            comparisonLimitReached = resolution.ComparisonLimitReached,
            generatedAt = resolution.GeneratedAt,
            compared = resolution.Comparisons.Count,
            comparisons = resolution.Comparisons,
            persisted = true
        });
    }

    /// <summary>
    /// Compares the text of a memory that is not saved yet with existing memories. Nothing is stored.
    /// </summary>
    private static async Task<IResult> CompareAsync(
        SimilarMemoriesRequest request,
        MemoryResolutionService service,
        IServiceProvider services,
        IHostApplicationLifetime lifetime,
        ILogger<MemoryResolutionService> logger,
        CancellationToken cancellationToken)
    {
        if (request.Validate() is { Count: > 0 } errors)
        {
            return Results.ValidationProblem(errors);
        }

        try
        {
            var runtime = services.GetService<ModelRuntime>();
            var isOnline = OnlineModel.Parse(request.Model) is not null;
            // The caller may stop waiting, but its next chat message needs the same model. Let the load finish.
            // An online chat does not need a local model, so only use one that is already loaded.
            using var lease = runtime is null ? null
                : isOnline ? await runtime.TryAcquireLoadedAsync(cancellationToken)
                : await runtime.AcquireAsync(request.Model, lifetime.ApplicationStopping);

            if (isOnline && runtime is not null && lease is null)
            {
                return Results.NotFound(new { error = "No local model is loaded." });
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            var content = request.Content!.Trim();
            var report = await service.ResolveAsync(new StoredMemoryCandidate(
                Id: Guid.NewGuid(),
                UserId: UserId,
                Subject: "",
                Content: content,
                Type: "semantic",
                Tags: [],
                Evidence: content,
                Importance: 0.5,
                Status: CandidateStatus.Pending,
                CreatedAt: DateTimeOffset.UtcNow), timeout.Token);

            return Results.Ok(new
            {
                comparisonLimitReached = report.ComparisonLimitReached,
                comparisons = report.Comparisons
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Comparing a new memory timed out.");

            return Results.Problem(
                title: "Memory comparison timed out.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            logger.LogWarning("Comparing a new memory failed: {ExceptionType}.", exception.GetType().Name);

            return Results.Problem(title: "Memory comparison failed.", statusCode: StatusCodes.Status502BadGateway);
        }
    }

    internal static bool IsExpected(Exception exception) => exception is
        HttpRequestException or
        JsonException or
        InvalidDataException or
        IOException or
        InvalidOperationException or
        KeyNotFoundException or
        FormatException or
        OverflowException or
        TimeoutException or
        UnauthorizedAccessException or
        System.ComponentModel.Win32Exception;
}
