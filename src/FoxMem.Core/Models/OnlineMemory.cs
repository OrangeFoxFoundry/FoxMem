namespace FoxMem.Core.Models;

/// <summary>
/// What the user allowed for memories in a chat with an online model. The chat page sends this with each message, and
/// the API refuses to go beyond it.
/// </summary>
public enum OnlineMemoryUse
{
    /// <summary>No memories are sent.</summary>
    Off,
    /// <summary>A local model must check that the memories are related. The user is asked again if none is loaded.</summary>
    Checked,
    /// <summary>The user also agreed to send memories that no local model has checked.</summary>
    Unchecked,
    /// <summary>The user turned on the setting that always sends memories, which also covers unchecked ones.</summary>
    Always
}

/// <summary>
/// A memory that was sent with a message. Only its ID is saved with the chat, so deleting a memory also removes it from
/// here. Content is null if it was deleted, and IsChanged means that the memory was edited after it was sent.
/// </summary>
public sealed record SentMemory(Guid Id, string? Content, bool IsChanged);
