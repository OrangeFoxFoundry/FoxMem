using System.Net;
using FoxMem.Api.BackgroundServices;
using FoxMem.Core.Models;
using FoxMem.Web.Services;
using Microsoft.Extensions.Configuration;

namespace FoxMem.Tests.Integration;

public sealed class BackupApiTests
{
    [Fact]
    public async Task BackupRequiresKeyAndRoundTripsThroughTheWebClient()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var unauthenticated = factory.CreateClient();
        using var denied = await unauthenticated.GetAsync("/api/backup/file", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using var client = factory.CreateAuthenticatedClient();
        var api = new BackupApiClient(client);
        await CreateChatAsync(client);
        byte[] file;
        using (var download = await api.DownloadAsync(ct))
        {
            file = await download.Content.ReadAsByteArrayAsync(ct);
        }

        await CreateChatAsync(client);
        var upload = await api.UploadAsync(new MemoryStream(file), ct);
        Assert.Equal(1, upload.Summary.Chats);
        Assert.Equal(2, (await api.GetStatusAsync(ct)).Current.Chats);

        await api.RestoreAsync(upload.Id, ct);
        var status = await api.GetStatusAsync(ct);
        Assert.Equal((1, 2), (status.Current.Chats, status.Previous!.Chats));

        await api.UndoAsync(ct);
        Assert.Equal(2, (await api.GetStatusAsync(ct)).Current.Chats);
    }

    [Fact]
    public async Task ErrorsReachTheUser()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var api = new BackupApiClient(client);

        var invalid = await Assert.ThrowsAsync<InvalidDataException>(() => api.UploadAsync(new MemoryStream([1, 2, 3]), ct));
        Assert.Contains("not a FoxMem backup", invalid.Message);
        var nothing = await Assert.ThrowsAsync<InvalidDataException>(() => api.UndoAsync(ct));
        Assert.Equal("There is no restore to undo.", nothing.Message);

        using var download = await api.DownloadAsync(ct);
        var upload = await api.UploadAsync(await download.Content.ReadAsStreamAsync(ct), ct);
        await api.DiscardAsync(upload.Id, ct);
        var gone = await Assert.ThrowsAsync<InvalidDataException>(() => api.RestoreAsync(upload.Id, ct));
        Assert.Contains("Choose the file again", gone.Message);
    }

    [Fact]
    public async Task DiscardingLearningJobsCancelsOnlyEarlierOnes()
    {
        var ct = TestContext.Current.CancellationToken;
        var queue = new MemoryLearningQueue(new ConfigurationBuilder()
            .AddInMemoryCollection([new("FoxMem:Learning:Enabled", "true")]).Build());
        Assert.True(queue.TryEnqueue(new MemoryLearningJob("local", "model", "Before")));
        queue.DiscardJobs();
        Assert.True(queue.TryEnqueue(new MemoryLearningJob("local", "model", "After")));

        await using var jobs = queue.ReadAllAsync(ct).GetAsyncEnumerator(ct);
        Assert.True(await jobs.MoveNextAsync());
        Assert.True(jobs.Current.Discarded.IsCancellationRequested);
        Assert.True(await jobs.MoveNextAsync());
        Assert.False(jobs.Current.Discarded.IsCancellationRequested);
    }

    private static async Task CreateChatAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/chat-sessions", new { model = "test-model" },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
