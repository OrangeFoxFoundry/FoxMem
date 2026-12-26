using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FoxMem.ModelManagement;
using FoxMem.Providers.Abstractions;
using FoxMem.Providers.OpenAI;

namespace FoxMem.Api;

internal sealed class LocalChatProvider : ILlmProvider
{
    private readonly ModelRuntime _runtime;
    private readonly ModelLibrary _library;
    private readonly OpenAiCompatibleProvider _provider;

    public LocalChatProvider(HttpClient client, ModelRuntime runtime, ModelLibrary library)
    {
        _runtime = runtime;
        _library = library;
        client.DefaultRequestHeaders.Authorization = new("Bearer", runtime.ApiKey);
        _provider = new OpenAiCompatibleProvider(client);
    }

    public Task<HttpResponseMessage> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        var data = _library.List().Where(m => m.Available)
            .Select(m => new { id = m.Id, name = m.FileName, @object = "model", owned_by = "local" });
        return Task.FromResult(new HttpResponseMessage
        {
            Content = JsonContent.Create(new { @object = "list", data })
        });
    }

    public async Task<HttpResponseMessage> ChatAsync(JsonObject request, CancellationToken cancellationToken = default)
    {
        using var lease = await _runtime.AcquireAsync(null, cancellationToken);
        request["model"] = _runtime.Active;
        var response = await _provider.ChatAsync(request, cancellationToken);
        if (request["stream"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
        {
            try
            {
                await response.Content.LoadIntoBufferAsync(cancellationToken);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        return response;
    }

    // The gateway already holds a lease, so the model cannot change between counting and sending.
    public Task<int?> GetContextSizeAsync(CancellationToken cancellationToken = default) =>
        _provider.GetContextSizeAsync(cancellationToken);

    public Task<int?> CountTokensAsync(JsonObject request, CancellationToken cancellationToken = default) =>
        _provider.CountTokensAsync(request, cancellationToken);
}
