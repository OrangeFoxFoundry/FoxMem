using System.Text.Json;
using Engram.Application.Memory;

namespace Engram.Api.Endpoints;

public static class MemoryExtractionEndpoints
{
    public static IEndpointRouteBuilder MapMemoryExtractionEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/memory-candidates");

        group.MapPost("/preview", PreviewAsync);

        return app;
    }

    private static async Task<IResult> PreviewAsync(
        MemoryPreviewRequest request,
        IGeneralMemoryExtractor extractor,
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
                error = "The message is empty, too long, " +
                        "or rejected by the extraction policy."
            });
        }

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(TimeSpan.FromMinutes(2));

        try
        {
            var candidates = await extractor.ExtractAsync(
                request.Model,
                request.Message!,
                timeout.Token);

            var accepted = candidates
                .Select(candidate => policy.Validate(
                    request.Message!, candidate))
                .OfType<GeneralMemoryCandidate>()
                .ToArray();

            return Results.Ok(new
            {
                candidates = accepted,
                rejected = candidates.Count - accepted.Length,
                persisted = false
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
                title: "Memory extraction failed.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}

public sealed record MemoryPreviewRequest(
    string? Model,
    string? Message);