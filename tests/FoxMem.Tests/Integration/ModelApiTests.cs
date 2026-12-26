using System.Net;
using System.Net.Http.Json;
using FoxMem.ModelManagement;

namespace FoxMem.Tests.Integration;

public sealed class ModelApiTests
{
    [Fact]
    public async Task ExternalProvidersDoNotExposeLocalModelControls()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        using var result = await client.GetAsync("/api/models", ct);
        Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
    }

    [Fact]
    public async Task DownloadFolderCanBeChangedAndReset()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: true);
        using var client = factory.CreateAuthenticatedClient();
        var original = (await client.GetFromJsonAsync<ModelStatus>("/api/models", ct))!.DownloadFolder;
        var chosen = Path.Combine(Path.GetDirectoryName(factory.DatabasePath)!, "downloads");

        using var changed = await client.PutAsJsonAsync("/api/models/folder", new ModelFolder(chosen), ct);
        changed.EnsureSuccessStatusCode();
        Assert.Equal(chosen, (await client.GetFromJsonAsync<ModelStatus>("/api/models", ct))!.DownloadFolder);

        using var invalid = await client.PutAsJsonAsync("/api/models/folder", new ModelFolder("relative"), ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        using var reset = await client.PutAsJsonAsync("/api/models/folder", new ModelFolder(null), ct);
        reset.EnsureSuccessStatusCode();
        Assert.Equal(original, (await client.GetFromJsonAsync<ModelStatus>("/api/models", ct))!.DownloadFolder);
    }

    [Fact]
    public async Task ImportRequiresAuthenticationAndOnlyExposesTheFilename()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new FoxMemApiFactory(managed: true);
        using var guest = factory.CreateClient();
        var file = Path.ChangeExtension(factory.DatabasePath, "gguf");
        File.WriteAllBytes(file, [.. "GGUF"u8, .. new byte[32]]);
        var request = new ModelImport(file);
        using var denied = await guest.PostAsJsonAsync("/api/models/import", request, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using var client = factory.CreateAuthenticatedClient();
        using var imported = await client.PostAsJsonAsync("/api/models/import", request, ct);
        imported.EnsureSuccessStatusCode();
        var status = await client.GetFromJsonAsync<ModelStatus>("/api/models", ct);
        Assert.NotNull(status);
        Assert.Null(status.Active);
        var model = Assert.Single(status.Library);
        Assert.Equal(ModelSource.Imported, model.Source);
        var models = await client.GetStringAsync("/v1/models", ct);
        Assert.Contains(model.FileName, models);
        Assert.DoesNotContain("FoxMem.IntegrationTests", models);

        using var unknown = await client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = file,
            messages = new[] { new { role = "user", content = "Test" } }
        }, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        using var removed = await client.PostAsJsonAsync("/api/models/remove", new ModelSelection(model.Id), ct);
        removed.EnsureSuccessStatusCode();
        Assert.True(File.Exists(file));
    }
}
