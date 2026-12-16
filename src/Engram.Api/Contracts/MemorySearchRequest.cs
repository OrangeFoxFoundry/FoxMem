namespace Engram.Api.Contracts;

public sealed record MemorySearchRequest(
    string? Query,
    int Limit = 10);