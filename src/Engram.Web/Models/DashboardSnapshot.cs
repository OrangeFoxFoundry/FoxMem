using Engram.Web.Contracts;

namespace Engram.Web.Models;

public sealed record DashboardSnapshot(
    MemoryDto[] Memories,
    MemoryCandidateDto[] PendingCandidates,
    DateTimeOffset RetrievedAt);