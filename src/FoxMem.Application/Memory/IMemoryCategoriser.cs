using FoxMem.Core.Models;

namespace FoxMem.Application.Memory;

/// <summary>Suggests how to file a memory. It never sees or changes anything except the text it is given.</summary>
public interface IMemoryCategoriser
{
    /// <param name="content">The text of the memory.</param>
    /// <param name="subjects">Subjects already in use, so that related memories are filed near each other.</param>
    Task<MemoryCategories> SuggestAsync(string content, IReadOnlyList<string> subjects,
        CancellationToken cancellationToken = default);
}
