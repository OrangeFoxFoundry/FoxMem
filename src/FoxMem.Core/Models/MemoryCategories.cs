namespace FoxMem.Core.Models;

/// <summary>How a memory is filed. Search uses the subject and tags as well as the text.</summary>
public sealed record MemoryCategories(MemoryType Type, string? Subject, string[] Tags);

/// <summary>New categories for a memory. UpdatedAt says which version of the memory they were chosen for.</summary>
public sealed record MemoryCategoryChange(Guid Id, DateTimeOffset UpdatedAt, MemoryCategories Categories);

/// <summary>What <see cref="Abstractions.IMemoryCategoryStore.UndoAsync"/> can put back.</summary>
public sealed record MemoryCategoryUndo(int Count, DateTimeOffset ChangedAt);
