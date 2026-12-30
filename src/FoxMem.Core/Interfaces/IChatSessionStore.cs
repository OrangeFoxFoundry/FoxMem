using FoxMem.Core.Models;

namespace FoxMem.Core.Abstractions;

public interface IChatSessionStore
{
    Task<IReadOnlyList<ChatSession>> ListAsync(string userId, CancellationToken ct = default);
    /// <summary>Looks up the memories that were sent for each reply, as only their IDs are saved with it.</summary>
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
    /// <summary>
    /// Saves a new summary and adds its cost to the earlier ones. The user's corrections stay as they are in the
    /// database, as they may have changed since. Returns false if the chat is gone or already has another summary.
    /// </summary>
    Task<bool> SaveSummaryAsync(string userId, Guid id, int previousThrough, ChatSummary summary,
        CancellationToken ct = default);
    /// <summary>Returns false if the chat has no summary.</summary>
    Task<bool> CorrectSummaryAsync(string userId, Guid id, string corrections, CancellationToken ct = default);
}
