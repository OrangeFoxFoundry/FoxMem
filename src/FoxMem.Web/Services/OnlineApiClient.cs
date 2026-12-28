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

    public async Task SetAsync(string id, bool on, CancellationToken ct)
    {
        using var response = await _client.PutAsJsonAsync($"{Route}/{Uri.EscapeDataString(id)}", new OnlineSwitch(on), ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync<Problem>(ct);
            throw new InvalidDataException(error?.Detail ?? "FoxMem could not save this setting.");
        }
    }

    private sealed record Problem(string? Detail);
}
