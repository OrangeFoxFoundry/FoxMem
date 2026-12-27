namespace FoxMem.Launcher;

internal static class ServiceLogs
{
    private const string Prefix = "desktop-";
    private const int RunsToKeep = 10;

    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxMem", "Launcher", "logs");

    /// <summary>Creates a folder for this run and removes older desktop runs. Other folders are left alone.</summary>
    public static string CreateRun(string root)
    {
        var name = $"{Prefix}{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}";
        var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var old = Directory.GetDirectories(root, Prefix + "*").OrderDescending(StringComparer.Ordinal).Skip(RunsToKeep);
        foreach (var path in old)
        {
            try
            {
                Directory.Delete(path, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A log may be open in an editor. The next run tries again.
            }
        }

        return folder;
    }

    /// <summary>
    /// Copies service output until it ends. Keeps reading if the file cannot be written, because a full pipe
    /// would block the service.
    /// </summary>
    public static async Task CopyAsync(Stream source, string path)
    {
        FileStream? file = null;
        try
        {
            var buffer = new byte[8192];
            var writable = true;
            int count;
            while ((count = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (!writable)
                {
                    continue;
                }

                try
                {
                    // Unbuffered, so the last lines survive a crash.
                    file ??= new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 0);
                    await file.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    writable = false;
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The service has gone.
        }
        finally
        {
            if (file != null)
            {
                await file.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
