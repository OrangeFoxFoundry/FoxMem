using FoxMem.ModelManagement;

namespace FoxMem.Tests.Models;

public sealed class ServerLogTests : IDisposable
{
    private const string Key = "0123456789ABCDEF";
    private readonly string _folder = Directory.CreateTempSubdirectory("FoxMem-ServerLog-").FullName;
    private string Current => Path.Combine(_folder, ServerLog.FileName);
    private string Previous => Path.Combine(_folder, ServerLog.PreviousFileName);

    [Theory]
    [InlineData("srv start: couldn't bind HTTP server socket, hostname: 127.0.0.1, port: 8080", "Port 8080")]
    [InlineData("error: invalid argument: --unknown", "startup setting")]
    [InlineData("error loading model: unknown model architecture: 'demo'", "does not support")]
    [InlineData("error loading model: unable to allocate Vulkan0 buffer", "Not enough memory")]
    [InlineData("gguf_init_from_reader: failed to read header", "damaged")]
    [InlineData("error loading model: missing tensor 'output.weight'", "missing tensor 'output.weight'")]
    public async Task ExplainsFailures(string line, string expected)
    {
        using var log = new ServerLog(_folder, Key);
        await log.CopyAsync(new StringReader($"{line}\nE srv load_model: failed to load model, 'C:\\private\\a.gguf'"));

        Assert.Contains(expected, log.Reason);
        Assert.DoesNotContain("private", log.Reason);
    }

    [Theory]
    [InlineData("loading model")]
    [InlineData(@"error loading model: failed to load model from C:\private\a.gguf")]
    [InlineData("error loading model: failed to load model from /private/a.gguf")]
    public async Task GivesNoReasonWhenThereIsNothingSafeToShow(string line)
    {
        using var log = new ServerLog(_folder, Key);
        await log.CopyAsync(new StringReader(line));

        Assert.Null(log.Reason);
    }

    [Fact]
    public async Task LeavesOutKeys()
    {
        using (var log = new ServerLog(_folder, Key))
        {
            await log.CopyAsync(new StringReader($"first\nsrv init: api_keys: ****CDEF\nvalue {Key}\nlast"));
        }

        var text = await File.ReadAllTextAsync(Current, TestContext.Current.CancellationToken);
        Assert.Contains("first", text);
        Assert.Contains("last", text);
        Assert.DoesNotContain("CDEF", text);
    }

    [Fact]
    public async Task ReadsButDoesNotSaveOutputAfterClosing()
    {
        var log = new ServerLog(_folder, Key);
        await log.CopyAsync(new StringReader("starting"));
        log.Dispose();
        var later = new StringReader("a private message\nfailed to allocate");
        await log.CopyAsync(later);

        Assert.Null(log.Reason);
        var text = await File.ReadAllTextAsync(Current, TestContext.Current.CancellationToken);
        Assert.Equal("starting" + Environment.NewLine, text);
        Assert.Throws<ObjectDisposedException>(() => later.Peek());
    }

    [Fact]
    public async Task LimitsTheSizeAndKeepsTheNewestOutput()
    {
        using (var log = new ServerLog(_folder, Key, 5000))
        {
            var lines = Enumerable.Range(0, 1000).Select(value => $"line {value}").Append(new string('x', 20000));
            await log.CopyAsync(new StringReader(string.Join('\n', lines) + "\nthe end"));
        }

        Assert.InRange(new FileInfo(Current).Length, 1, 5000);
        Assert.InRange(new FileInfo(Previous).Length, 1, 5000);
        Assert.Contains("the end", await File.ReadAllTextAsync(Current, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task KeepsThePreviousLoad()
    {
        foreach (var name in new[] { "first", "second", "third" })
        {
            using var log = new ServerLog(_folder, Key);
            await log.CopyAsync(new StringReader(name));
        }

        var ct = TestContext.Current.CancellationToken;
        Assert.Contains("third", await File.ReadAllTextAsync(Current, ct));
        Assert.Contains("second", await File.ReadAllTextAsync(Previous, ct));
    }

    [Fact]
    public async Task ExplainsFailuresWhenTheLogCannotBeWritten()
    {
        using var log = new ServerLog(Path.Combine(_folder, "missing"), Key);
        await log.CopyAsync(new StringReader("failed to allocate"));

        Assert.Contains("Not enough memory", log.Reason);
    }

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }
}
