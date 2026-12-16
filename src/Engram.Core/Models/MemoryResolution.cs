namespace Engram.Core.Models;

public sealed record MemoryResolutionResult(
    Guid ExistingMemoryId,
    Guid CandidateId,
    MemoryRelationship Relationship);