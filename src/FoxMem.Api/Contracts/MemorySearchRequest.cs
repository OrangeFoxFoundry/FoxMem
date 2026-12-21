namespace FoxMem.Api.Contracts;

public sealed record MemorySearchRequest(
    string? Query,
    int Limit = 10);
