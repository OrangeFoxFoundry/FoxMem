using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IChatSessionStore
{
    Task<IReadOnlyList<ChatSession>> ListAsync(string userId, CancellationToken ct = default);
    Task<ChatSessionDetail?> GetAsync(string userId, Guid id, CancellationToken ct = default);
    Task<ChatSession> CreateAsync(string userId, string model, CancellationToken ct = default);
    Task<bool> ChangeModelAsync(string userId, Guid id, string previous, string model, CancellationToken ct = default);
    Task<bool> RenameAsync(string userId, Guid id, string title, CancellationToken ct = default);
    Task<bool> DeleteAsync(string userId, Guid id, CancellationToken ct = default);
    Task<ChatAppendResult> AppendAsync(string userId, Guid id, int expectedCount,
        string role, string content, bool isPartial, ReplyDetails? details = null, CancellationToken ct = default);
    /// <summary>
    /// Replaces the last reply and, if <paramref name="question"/> is set, the message it answers. A message
    /// without a reply can only be replaced along with a new reply. Reports a conflict and changes nothing
    /// unless the last message is the one saved at <paramref name="previous"/>.
    /// </summary>
    Task<ChatAppendResult> ReplaceReplyAsync(string userId, Guid id, DateTimeOffset previous, string? question,
        string content, bool isPartial, ReplyDetails? details = null, CancellationToken ct = default);
}
