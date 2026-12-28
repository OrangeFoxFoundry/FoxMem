using FoxMem.Launcher;

namespace FoxMem.Tests.Launcher;

public sealed class ServiceLogsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FoxMem-Logs-").FullName;

    [Fact]
    public void KeepsRecentDesktopRunsAndOtherFolders()
    {
        var script = Directory.CreateDirectory(Path.Combine(_root, "20200101-000000-1")).FullName;
        for (var day = 1; day <= 12; day++)
        {
            Directory.CreateDirectory(Path.Combine(_root, $"desktop-202001{day:00}-000000-000-1"));
        }

        var current = ServiceLogs.CreateRun(_root);

        Assert.True(Directory.Exists(current));
        Assert.True(Directory.Exists(script));
        Assert.Equal(10, Directory.GetDirectories(_root, "desktop-*").Length);
        Assert.False(Directory.Exists(Path.Combine(_root, "desktop-20200103-000000-000-1")));
        Assert.True(Directory.Exists(Path.Combine(_root, "desktop-20200104-000000-000-1")));
    }

    [Fact]
    public async Task CopiesOutputUnchanged()
    {
        var bytes = Enumerable.Range(0, 20000).Select(value => (byte)value).ToArray();
        var path = Path.Combine(_root, "api.stdout.log");

        await ServiceLogs.CopyAsync(new MemoryStream(bytes), path);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeepsReadingWhenTheLogCannotBeWritten()
    {
        var source = new MemoryStream(new byte[20000]);

        await ServiceLogs.CopyAsync(source, Path.Combine(_root, "missing", "api.stdout.log"));

        Assert.Equal(source.Length, source.Position);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }
}
