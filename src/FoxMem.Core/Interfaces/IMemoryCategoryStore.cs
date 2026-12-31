using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

/// <summary>Changes how memories are filed, never their text or dates, and can undo the latest run.</summary>
public interface IMemoryCategoryStore
{
    /// <summary>
    /// Files several memories at once. Changes with the same run ID are undone together, and a new run replaces the
    /// one before it. Memories that were edited or deleted since the change was suggested are left alone.
    /// </summary>
    /// <returns>The IDs of the memories that changed.</returns>
    Task<IReadOnlyList<Guid>> ApplyAsync(string userId, Guid runId, IReadOnlyList<MemoryCategoryChange> changes,
        CancellationToken cancellationToken = default);

    /// <summary>Returns null if there is nothing to undo.</summary>
    Task<MemoryCategoryUndo?> GetUndoAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Puts back the categories from before the latest run, except where they have been changed since.</summary>
    /// <returns>How many memories changed.</returns>
    Task<int> UndoAsync(string userId, CancellationToken cancellationToken = default);
}
