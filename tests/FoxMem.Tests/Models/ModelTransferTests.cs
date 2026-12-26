using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using FoxMem.ModelManagement;

namespace FoxMem.Tests.Models;

public sealed class ModelTransferTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private static readonly byte[] Data = [.. "GGUF"u8, .. Enumerable.Range(0, 128).Select(i => (byte)i)];
    private static readonly ModelDownload Model = new("sample", "test", Data.Length, 1, "revision",
        Convert.ToHexString(SHA256.HashData(Data)));
    private string Partial => Path.Combine(_root.FullName, "test.part");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandlesRangeAndFullResponsesOnResume(bool supportsRange)
    {
        File.WriteAllBytes(Partial, Data[..12]);
        using var client = new HttpClient(new DownloadHandler(request =>
        {
            Assert.Equal(12, request.Headers.Range?.Ranges.Single().From);
            if (!supportsRange)
            {
                return new HttpResponseMessage { Content = new ByteArrayContent(Data) };
            }

            var content = new ByteArrayContent(Data[12..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(12, Data.Length - 1, Data.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        }));
        await ModelTransfer.FetchAsync(client, Model.File, Partial, TestContext.Current.CancellationToken);
        Assert.Equal(Data, File.ReadAllBytes(Partial));
    }

    [Fact]
    public async Task RejectsCorruptionEvenWhenSizeAndHeaderMatch()
    {
        var bytes = Data.ToArray();
        bytes[^1]++;
        using var client = new HttpClient(new DownloadHandler(_ => new() { Content = new ByteArrayContent(bytes) }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModelTransfer.FetchAsync(client, Model.File, Partial, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RejectsWrongRangeBeforeAppending()
    {
        File.WriteAllBytes(Partial, Data[..20]);
        var content = new ByteArrayContent(Data[21..]);
        content.Headers.ContentRange = new ContentRangeHeaderValue(21, Data.Length - 1, Data.Length);
        using var client = new HttpClient(new DownloadHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModelTransfer.FetchAsync(client, Model.File, Partial, TestContext.Current.CancellationToken));
        Assert.Equal(Data[..20], File.ReadAllBytes(Partial));
    }

    [Fact]
    public async Task PauseKeepsBytesAndCancelDiscardsOnlyTheSelectedPartial()
    {
        var library = new ModelLibrary(_root.FullName, null);
        var id = ModelCatalogue.Models[0].FileName;
        var path = Path.Combine(library.Folder, id + ".part");
        File.WriteAllBytes(path, Data);
        using var downloads = new ModelDownloads(library, new HttpClient(new WaitingHandler()));
        Assert.Throws<InvalidDataException>(() => downloads.Start("../unknown"));
        downloads.Start(id);
        Assert.Throws<InvalidDataException>(() => downloads.Start(id));
        await downloads.StopAsync(id, false);
        Assert.Equal(Data, File.ReadAllBytes(path));
        Assert.Empty(library.List());
        await downloads.StopAsync(id, true);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task FolderChangesWaitForDownloadsAndNeverOverwriteFiles()
    {
        var library = new ModelLibrary(Path.Combine(_root.FullName, "models"), null);
        var id = ModelCatalogue.Models[0].FileName;
        var chosen = Path.Combine(_root.FullName, "chosen");
        using var downloads = new ModelDownloads(library, new HttpClient(new WaitingHandler()));
        File.WriteAllBytes(Path.Combine(library.Folder, id + ".part"), Data);
        Assert.Throws<InvalidDataException>(() => downloads.SetFolder(chosen));
        await downloads.StopAsync(id, true);

        downloads.Start(id);
        Assert.Throws<InvalidDataException>(() => downloads.SetFolder(chosen));
        await downloads.StopAsync(id, true);

        downloads.SetFolder(chosen);
        Assert.Equal(chosen, library.DownloadFolder);
        File.WriteAllBytes(Path.Combine(chosen, id), Data);
        Assert.Throws<InvalidDataException>(() => downloads.Start(id));
        Assert.Equal(Data, File.ReadAllBytes(Path.Combine(chosen, id)));
    }

    [Fact]
    public async Task EmbeddingDownloadResumesAfterAnInterruption()
    {
        var path = Path.Combine(_root.FullName, "models", "embedding.gguf");
        using var offline = new HttpClient(new DownloadHandler(_ => throw new HttpRequestException()));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            EmbeddingModel.DownloadAsync(offline, Model.File, path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path));

        File.WriteAllBytes(EmbeddingModel.Partial(path), Data[..12]);
        using var client = new HttpClient(new DownloadHandler(request =>
        {
            Assert.Equal(12, request.Headers.Range?.Ranges.Single().From);
            return new HttpResponseMessage { Content = new ByteArrayContent(Data) };
        }));
        await EmbeddingModel.DownloadAsync(client, Model.File, path, TestContext.Current.CancellationToken);
        Assert.Equal(Data, File.ReadAllBytes(path));
        Assert.False(File.Exists(EmbeddingModel.Partial(path)));
    }

    [Fact]
    public async Task EmbeddingDownloadDiscardsADamagedFile()
    {
        var path = Path.Combine(_root.FullName, "embedding.gguf");
        var bytes = Data.ToArray();
        bytes[^1]++;
        using var client = new HttpClient(new DownloadHandler(_ => new() { Content = new ByteArrayContent(bytes) }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            EmbeddingModel.DownloadAsync(client, Model.File, path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(EmbeddingModel.Partial(path)));
    }

    private sealed class DownloadHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(send(request));
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        }
    }

    public void Dispose() => _root.Delete(true);
}
