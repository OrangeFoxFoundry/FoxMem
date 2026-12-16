using Engram.Web.Contracts;

namespace Engram.Web.Services;

public interface IChatApiClient
{
    Task<ChatSessionDto[]> ListAsync(CancellationToken ct = default);
    Task<ChatSessionDetailDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<ChatSessionDto> CreateAsync(string model, CancellationToken ct = default);
    Task RenameAsync(Guid id, string title, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<ChatMessageDto> AppendAsync(Guid id, int expectedCount, string role,
        string content, bool isPartial, CancellationToken ct = default);
    Task<string[]> GetModelsAsync(CancellationToken ct = default);
    IAsyncEnumerable<string> StreamAsync(string model, IReadOnlyList<ChatMessageDto> messages,
        bool retrieveMemory, bool learnMemory, CancellationToken ct = default);
}
