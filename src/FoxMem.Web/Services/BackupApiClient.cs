using System.Net.Http.Headers;
using FoxMem.Core.Models;

namespace FoxMem.Web.Services;

public sealed class BackupApiClient
{
    private readonly HttpClient _client;
    private const string Route = "api/backup";

    public BackupApiClient(HttpClient client)
    {
        _client = client;
    }

    public async Task<BackupStatus> GetStatusAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "", null, ct);
        return await ReadAsync<BackupStatus>(response, ct);
    }

    /// <summary>The caller disposes the response, which holds the open download.</summary>
    public Task<HttpResponseMessage> DownloadAsync(CancellationToken ct) => SendAsync(HttpMethod.Get, "/file", null, ct);

    public async Task<BackupUpload> UploadAsync(Stream file, CancellationToken ct)
    {
        using var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await SendAsync(HttpMethod.Post, "/uploads", content, ct);
        return await ReadAsync<BackupUpload>(response, ct);
    }

    public async Task RestoreAsync(Guid id, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, $"/uploads/{id}/restore", null, ct)).Dispose();

    public async Task DiscardAsync(Guid id, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Delete, $"/uploads/{id}", null, ct)).Dispose();

    public async Task UndoAsync(CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, "/undo", null, ct)).Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Route + path) { Content = content };
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var error = await response.Content.ReadFromJsonAsync<Problem>(ct);
            throw new InvalidDataException(error?.Detail ?? "FoxMem could not finish. Please try again.");
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidDataException("Empty backup response.");

    private sealed record Problem(string? Detail);
}
