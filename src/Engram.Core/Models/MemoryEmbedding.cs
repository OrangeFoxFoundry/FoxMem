namespace Engram.Core.Models;

public sealed record MemoryEmbedding(
    string UserId,
    Guid MemoryId,
    string SpaceId,
    string ContentHash,
    float[] Vector)
{
    public int Dimensions => Vector.Length;
}