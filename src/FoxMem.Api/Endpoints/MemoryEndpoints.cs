using FoxMem.Api.Contracts;
using FoxMem.Api.DependencyInjection;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;

namespace FoxMem.Api.Endpoints;

public static class MemoryEndpoints
{
    private const string UserId = "local";

    public static IEndpointRouteBuilder MapMemoryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/memories");

        group.MapPost("", CreateAsync);
        group.MapGet("", GetAllAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapPost("/search", SearchAsync);
        group.MapPost("/similar", FindSimilarAsync);

        return app;
    }

    private static async Task<IResult> CreateAsync(MemoryRequest request, IMemoryStore store, CancellationToken ct)
    {
        var errors = request.Validate();

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var memory = request.ToMemory(UserId);

        await store.UpsertAsync(memory, ct);

        return Results.Created(
            $"/api/memories/{memory.Id}",
            memory);
    }

    private static async Task<IResult> GetAllAsync(IMemoryStore store, CancellationToken ct)
    {
        var memories = await store.GetAllAsync(UserId, ct);

        return Results.Ok(memories);
    }

    private static async Task<IResult> GetAsync(Guid id, IMemoryStore store, CancellationToken ct)
    {
        var memory = await store.GetAsync(UserId, id, ct);

        return memory is null ? Results.NotFound() : Results.Ok(memory);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        MemoryRequest request,
        IMemoryStore store,
        CancellationToken ct)
    {
        var errors = request.Validate();

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var existing = await store.GetAsync(UserId, id, ct);

        if (existing is null)
        {
            return Results.NotFound();
        }

        var updated = request.ToMemory(UserId, existing);

        await store.UpsertAsync(updated, ct);

        return Results.Ok(updated);
    }

    private static async Task<IResult> DeleteAsync(Guid id, IMemoryStore store, CancellationToken ct)
    {
        var deleted = await store.DeleteAsync(UserId, id, ct);

        return deleted ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> SearchAsync(
        MemorySearchRequest request,
        IMemoryRetriever retriever,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.Query))
        {
            errors["query"] = ["Query is required."];
        }
        else if (request.Query.Length > 16000)
        {
            errors["query"] = ["Query is too long."];
        }

        if (request.Limit is < 1 or > 100)
        {
            errors["limit"] = ["Limit must be between 1 and 100."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var results = await retriever.SearchAsync(UserId, request.Query!, request.Limit, ct);

        return Results.Ok(results);
    }

    /// <summary>Looks for memories like a new one before it is saved. This does not use the chat model.</summary>
    private static async Task<IResult> FindSimilarAsync(
        SimilarMemoriesRequest request,
        IMemoryStore store,
        [FromKeyedServices(FoxMemServiceCollectionExtensions.ResolutionCandidates)] IMemoryRetriever retriever,
        CancellationToken ct)
    {
        if (request.Validate() is { Count: > 0 } errors)
        {
            return Results.ValidationProblem(errors);
        }

        var content = request.Content!.Trim();
        var now = DateTimeOffset.UtcNow;
        var memories = await store.GetAllAsync(UserId, ct);
        // Letter case can matter, for example in units.
        var sameText = memories.FirstOrDefault(memory => !memory.IsExpired(now) && memory.Content == content);
        var results = await retriever.SearchAsync(UserId, content, limit: 4, cancellationToken: ct);

        return Results.Ok(new
        {
            sameText,
            similar = results.Select(result => result.Memory).Where(memory => memory.Id != sameText?.Id).Take(3),
            mentionsSecret = GeneralMemoryExtractionPolicy.MentionsSecret(content)
        });
    }
}
