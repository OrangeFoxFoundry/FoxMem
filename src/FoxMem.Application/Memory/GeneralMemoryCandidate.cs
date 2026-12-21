namespace FoxMem.Application.Memory;

public sealed record GeneralMemoryCandidate(
    string? Subject,
    string? Content,
    string? Type,
    string?[]? Tags,
    string? Evidence,
    double? Importance);
