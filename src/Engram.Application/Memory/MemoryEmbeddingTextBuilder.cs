using System.Security.Cryptography;
using System.Text;
using StoredMemory = Engram.Core.Models.Memory;

namespace Engram.Application.Memory;

public static class MemoryEmbeddingTextBuilder
{
    public static string Build(StoredMemory memory)
    {
        return
            $"Subject: {memory.Subject ?? string.Empty}\n" +
            $"Content: {memory.Content}\n" +
            $"Tags: {string.Join(", ", memory.Tags)}";
    }

    public static string ComputeHash(StoredMemory memory)
    {
        var text = Build(memory);

        var bytes = Encoding.UTF8.GetBytes(text);

        return Convert.ToHexString(
            SHA256.HashData(bytes));
    }
}