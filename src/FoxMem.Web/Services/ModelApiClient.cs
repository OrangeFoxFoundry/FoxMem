using System.Net;
using FoxMem.ModelManagement;

namespace FoxMem.Web.Services;

public enum ModelAction { Load, Unload, Remove, Download, Pause, Cancel }

public sealed class ModelApiClient
{
    private readonly HttpClient _client;
    private const string Route = "api/models";

    public ModelApiClient(HttpClient client)
    {
        _client = client;
    }

    public async Task<ModelStatus?> GetAsync(CancellationToken ct)
    {
        using var response = await _client.GetAsync(Route, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ModelStatus>(ct);
    }

    public async Task<string[]> DevicesAsync(CancellationToken ct) =>
        await _client.GetFromJsonAsync<string[]>($"{Route}/devices", ct) ?? [];

    public Task ImportAsync(string path, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "import", new ModelImport(path), ct);

    /// <summary>Changes the latest saved options, so a page left open does not restore old values.</summary>
    public async Task UpdateOptionsAsync(Func<ModelOptions, ModelOptions> change, CancellationToken ct)
    {
        var status = await GetAsync(ct) ?? throw new InvalidDataException("Local model management is off.");
        await SendAsync(HttpMethod.Put, "options", change(status.Options), ct);
    }

    public Task SetFolderAsync(string? path, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "folder", new ModelFolder(path), ct);

    public Task RunAsync(ModelAction action, string id, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, action.ToString().ToLowerInvariant(), new ModelSelection(id), ct);

    private async Task SendAsync<T>(HttpMethod method, string command, T payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{Route}/{command}") { Content = JsonContent.Create(payload) };
        using var response = await _client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync<Problem>(ct);
            throw new InvalidDataException(error?.Detail ?? "Unable to update your models.");
        }
    }

    private sealed record Problem(string? Detail);
}
