using FoxMem.Core.Models;

namespace FoxMem.Web.Services;

public sealed class OnlineApiClient
{
    private readonly HttpClient _client;
    private const string Route = "api/online";

    public OnlineApiClient(HttpClient client)
    {
        _client = client;
    }

    public async Task<OnlineProviderStatus[]> GetAsync(CancellationToken ct) =>
        await _client.GetFromJsonAsync<OnlineProviderStatus[]>(Route, ct) ?? [];

    public async Task<int> GetSendLimitAsync(CancellationToken ct) =>
        (await _client.GetFromJsonAsync<OnlineSendLimit>($"{Route}/send-limit", ct))?.Tokens ?? OnlineSendLimit.Default;

    public Task SetSendLimitAsync(int tokens, CancellationToken ct) =>
        PutAsync("send-limit", new OnlineSendLimit(tokens), ct);

    public Task SetAsync(string id, bool on, CancellationToken ct) =>
        PutAsync(Uri.EscapeDataString(id), new OnlineSwitch(on), ct);

    private async Task PutAsync<T>(string path, T value, CancellationToken ct)
    {
        using var response = await _client.PutAsJsonAsync($"{Route}/{path}", value, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync<Problem>(ct);
            throw new InvalidDataException(error?.Detail ?? "FoxMem could not save this setting.");
        }
    }

    private sealed record Problem(string? Detail);
}
