using Engram.Web.contracts;

namespace Engram.Web.Models;

public sealed record DashboardSnapshot(
    MemoryDto[] Memories,
    MemoryCandidateDto[] PendingCandidates,
    DateTimeOffset RetrievedAt);