using System.ComponentModel;
using System.Net;
using FoxMem.ModelManagement;

namespace FoxMem.Tests.Models;

public sealed class ModelStartupTests
{
    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public void DistinguishesLoadingFromReady(HttpStatusCode code, bool ready)
    {
        using var response = new HttpResponseMessage(code);
        Assert.Equal(ready, LlamaServer.Ready(response));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public void ReportsRejectedStartupChecksImmediately(HttpStatusCode code)
    {
        using var response = new HttpResponseMessage(code);
        var error = Assert.Throws<InvalidDataException>(() => LlamaServer.Ready(response));
        Assert.Contains($"HTTP {(int)code}", error.Message);
    }

    [Fact]
    public void AvoidsMemoryMappingUnlessConfigured()
    {
        using var server = new LlamaServer("llama-server.exe", Path.GetTempPath());
        var expected = Environment.GetEnvironmentVariable("LLAMA_ARG_LOAD_MODE") ?? "none";
        Assert.Equal(expected, server.CreateStartInfo().Environment["LLAMA_ARG_LOAD_MODE"]);
    }

    private static string CreateServer(DirectoryInfo folder, string output, int exitCode)
    {
        var server = Path.Combine(folder.FullName, "server.cmd");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(server, $"@echo {output} 1>&2\r\n@exit /b {exitCode}\r\n");
        }
        else
        {
            File.WriteAllText(server, $"#!/bin/sh\necho \"{output}\" >&2\nexit {exitCode}\n");
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return server;
    }

    [Theory]
    [InlineData("-fit,  --fit [on] adjust unset arguments to fit in device memory", true)]
    [InlineData("-ngl,  --n-gpu-layers N  number of layers to store in VRAM", false)]
    public async Task DetectsBuildsThatFitModelsThemselves(string help, bool expected)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var server = new LlamaServer(CreateServer(folder, help, 0), folder.FullName);
            Assert.Equal(expected, await server.CanFitAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void OnlyPassesGpuLayersWhenChosen()
    {
        Assert.DoesNotContain("--n-gpu-layers", LlamaServer.CreateArguments("a.gguf", "a", 4096, null));
        Assert.Equal(["--n-gpu-layers", "0"], LlamaServer.CreateArguments("a.gguf", "a", 4096, 0)[^2..]);
    }

    [Fact]
    public async Task ShowsWhyTheServerExitedAndSavesItsOutput()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const string error = "E llama_model_load: error loading model: unknown model architecture: 'demo'";
            var server = CreateServer(folder, error, 1);
            var path = Path.Combine(folder.FullName, "demo.gguf");
            File.WriteAllBytes(path, [.. "GGUF"u8, .. new byte[32]]);
            var library = new ModelLibrary(folder.FullName, path);
            using var runtime = new ModelRuntime(library, server);
            using var downloads = new ModelDownloads(library, new HttpClient());

            var ct = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<InvalidDataException>(() => runtime.AcquireAsync(ModelLibrary.LauncherId, ct));

            Assert.Contains("does not support the model", runtime.Status(downloads).LoadError);
            var log = await File.ReadAllTextAsync(Path.Combine(folder.FullName, ServerLog.FileName), ct);
            Assert.Contains(error, log);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task FailedStartupRemainsVisibleAfterRefresh()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "demo.gguf");
            File.WriteAllBytes(path, [.. "GGUF"u8, .. new byte[32]]);
            var library = new ModelLibrary(folder.FullName, path);
            using var runtime = new ModelRuntime(library, Path.Combine(folder.FullName, "missing.exe"));
            using var downloads = new ModelDownloads(library, new HttpClient());
            await Assert.ThrowsAsync<Win32Exception>(() =>
                runtime.AcquireAsync(ModelLibrary.LauncherId, TestContext.Current.CancellationToken));

            var status = runtime.Status(downloads);
            Assert.False(status.Changing);
            Assert.Null(status.Loading);
            Assert.Null(status.Active);
            Assert.NotNull(status.LoadError);
            Assert.DoesNotContain(folder.FullName, status.LoadError);
            Assert.Equal(status.LoadError, runtime.Status(downloads).LoadError);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
