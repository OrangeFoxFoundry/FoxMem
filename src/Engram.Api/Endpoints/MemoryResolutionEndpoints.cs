using System.Text.Json;
using Engram.Application.Memory;
using Engram.Core.Abstractions;
using Engram.Core.Models;
namespace Engram.Api.Endpoints;

public static class MemoryResolutionEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapMemoryResolutionEndpoints(
        this IEndpointRouteBuilder app)
    {
        app.MapPost(
            "/api/memory-candidates/{id:guid}/resolve",
            ResolveAsync);

        app.MapGet(
            "/api/memory-candidates/{id:guid}/resolution",
            GetResolutionAsync);

        return app;
    }

    private static async Task<IResult> ResolveAsync(Guid id, 
    IMemoryCandidateStore candidateStore,
    IMemoryResolutionStore resolutionStore,
    MemoryResolutionService service,
    ILogger<MemoryResolutionService> logger,
    CancellationToken cancellationToken)
    {
        var candidate = await candidateStore.GetAsync(
            UserId,
            id,
            cancellationToken);

        if (candidate is null)
            return Results.NotFound();

        if (candidate.Status != "pending")
        {
            return Results.Conflict(new
            {
                error = "Only pending candidates can be resolved."
            });
        }

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            var generatedAt = DateTimeOffset.UtcNow;

            var report = await service.ResolveAsync(
                candidate,
                timeout.Token);

            var stored = new StoredMemoryResolution(
                CandidateId: candidate.Id,
                UserId: candidate.UserId,
                Recommendation: report.Recommendation,
                ComparisonLimitReached: report.ComparisonLimitReached,
                GeneratedAt: generatedAt,

                Comparisons: report.Comparisons
                    .Select(comparison =>
                        new StoredMemoryResolutionComparison(
                            comparison.MemoryId,
                            comparison.Relationship))
                    .ToArray());

            var saved = await resolutionStore.SaveAsync(
                stored,
                timeout.Token);

            if (!saved)
            {
                return Results.Conflict(new
                {
                    error = "Candidate is no longer pending, " +
                            "or a newer resolution already exists."
                });
            }

            return Results.Ok(new
            {
                candidateId = report.CandidateId,
                recommendation = report.Recommendation,
                comparisonLimitReached = report.ComparisonLimitReached,
                generatedAt,
                compared = report.Comparisons.Count,

                comparisons = report.Comparisons.Select(
                    comparison => new
                    {
                        memoryId = comparison.MemoryId,
                        subject = comparison.Subject,
                        content = comparison.Content,
                        relationship = comparison.Relationship
                            .ToString()
                            .ToLowerInvariant()
                    }),

                persisted = true
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Memory resolution timed out for {CandidateId}.",
                id);

            return Results.Problem(
                title: "Memory resolution timed out.",
                statusCode:
                    StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception exception) when (exception is
                HttpRequestException or
                JsonException or
                InvalidDataException or
                IOException or
                InvalidOperationException or
                KeyNotFoundException or
                FormatException or
                OverflowException)
            {
                logger.LogWarning(
                    "Memory resolution failed for {CandidateId}: " +
                    "{ExceptionType}.",
                    id,
                    exception.GetType().Name);

                return Results.Problem(
                    title: "Memory resolution failed.",
                    statusCode:
                        StatusCodes.Status502BadGateway);
            }
        }


    private static async Task<IResult> GetResolutionAsync(
        Guid id,
        IMemoryResolutionStore resolutionStore,
        ILogger<MemoryResolutionService> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Retrieving resolution for user {UserId}, candidate {CandidateId}",
            UserId,
            id);

        var resolution = await resolutionStore.GetAsync(
            UserId,
            id,
            cancellationToken);

        if (resolution is null)
        {
            logger.LogWarning(
                "No stored resolution found for candidate {CandidateId}",
                id);

            return Results.NotFound(new
            {
                error = "Stored resolution not found",
                candidateId = id
            });
        }

        logger.LogInformation(
            "Successfully retrieved resolution for candidate {CandidateId}",
            id);

        return Results.Ok(new
        {
            candidateId = resolution.CandidateId,
            recommendation = resolution.Recommendation,
            comparisonLimitReached = resolution.ComparisonLimitReached,
            generatedAt = resolution.GeneratedAt,
            compared = resolution.Comparisons.Count,

            comparisons = resolution.Comparisons.Select(
                comparison => new
                {
                    memoryId = comparison.MemoryId,
                    relationship = comparison.Relationship
                        .ToString()
                        .ToLowerInvariant()
                }),

            persisted = true
        });
    }
}
    
