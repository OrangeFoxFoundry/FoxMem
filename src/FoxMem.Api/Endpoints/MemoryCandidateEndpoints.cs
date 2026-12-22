using System.Text.Json;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Core.Models;

namespace FoxMem.Api.Endpoints;

public static class MemoryCandidateEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapMemoryCandidateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/memory-candidates");

        group.MapPost("", SubmitAsync);
        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/{id:guid}/approve", ApproveAsync);
        group.MapPost("/{id:guid}/reject", RejectAsync);

        return app;
    }

    private static async Task<IResult> SubmitAsync(
        MemoryPreviewRequest request,
        MemoryCandidateLearningService service,
        GeneralMemoryExtractionPolicy policy,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Model) ||
            request.Model.Length > 256)
        {
            return Results.BadRequest(new
            {
                error = "A valid model identifier is required."
            });
        }

        if (!policy.CanProcess(request.Message))
        {
            return Results.BadRequest(new
            {
                error = "Message rejected by extraction policy."
            });
        }

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(TimeSpan.FromMinutes(2));

        try
        {
            var candidates = await service.ProposeAsync(
                UserId,
                request.Model,
                request.Message!,
                timeout.Token);

            return Results.Ok(new
            {
                candidates,
                count = candidates.Count
            });
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem(
                title: "Memory extraction timed out.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception exception)
            when (exception is (
                HttpRequestException or
                JsonException or
                InvalidDataException or
                KeyNotFoundException or
                InvalidOperationException or
                FormatException or
                OverflowException))
        {
            return Results.Problem(
                title: "Memory candidate extraction failed.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> ListAsync(
        IMemoryCandidateStore store,
        CancellationToken cancellationToken,
        string? status = nameof(CandidateStatus.Pending),
        int limit = 100)
    {
        status = status?.Trim();
        CandidateStatus? filter = null;

        if (!string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<CandidateStatus>(status, true, out var parsed) ||
                !string.Equals(Enum.GetName(parsed), status, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Invalid candidate status." });
            }

            filter = parsed;
        }

        var candidates = await store.ListAsync(UserId, filter, limit, cancellationToken);

        return Results.Ok(new
        {
            candidates,
            count = candidates.Count
        });
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        IMemoryCandidateStore store,
        CancellationToken cancellationToken)
    {
        var candidate = await store.GetAsync(
            UserId,
            id,
            cancellationToken);

        return candidate is null
            ? Results.NotFound()
            : Results.Ok(candidate);
    }

    private static Task<IResult> ApproveAsync(Guid id, IMemoryCandidateStore store, CancellationToken cancellationToken)
    {
        return ReviewAsync(
            id,
            true,
            store,
            cancellationToken);
    }

    private static Task<IResult> RejectAsync(Guid id, IMemoryCandidateStore store, CancellationToken cancellationToken)
    {
        return ReviewAsync(
            id,
            false,
            store,
            cancellationToken);
    }

    private static async Task<IResult> ReviewAsync(
        Guid id,
        bool approve,
        IMemoryCandidateStore store,
        CancellationToken cancellationToken)
    {
        var result = await store.ReviewAsync(
            UserId,
            id,
            approve,
            cancellationToken);

        return result switch
        {
            CandidateReviewResult.Approved =>
                Results.Ok(new
                {
                    status = CandidateStatus.Approved,
                    memoryId = id
                }),

            CandidateReviewResult.Rejected =>
                Results.Ok(new
                {
                    status = CandidateStatus.Rejected,
                    candidateId = id
                }),

            CandidateReviewResult.NotFound =>
                Results.NotFound(),

            CandidateReviewResult.AlreadyReviewed =>
                Results.Conflict(new
                {
                    error = "Candidate has already been reviewed."
                }),

            CandidateReviewResult.Conflict =>
                Results.Conflict(new
                {
                    error = "Candidate conflicts with an " +
                            "existing memory."
                }),

            _ => Results.StatusCode(
                StatusCodes.Status500InternalServerError)
        };
    }
}
