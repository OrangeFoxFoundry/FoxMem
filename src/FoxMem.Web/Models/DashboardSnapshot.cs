using FoxMem.Web.Contracts;

namespace FoxMem.Web.Models;

public sealed record DashboardSnapshot(
    MemoryDto[] Memories,
    MemoryCandidateDto[] PendingCandidates,
    DateTimeOffset RetrievedAt);
