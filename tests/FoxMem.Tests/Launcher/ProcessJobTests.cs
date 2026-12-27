using System.Diagnostics;
using FoxMem.Launcher;

namespace FoxMem.Tests.Launcher;

public sealed class ProcessJobTests
{
    [Fact]
    public void ClosingTheJobEndsItsProcesses()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Job objects are specific to Windows.");
        // Loopback ping is a simple console program that keeps running without input.
        var info = new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(info)!;
        try
        {
            using (var job = new ProcessJob())
            {
                Assert.True(job.TryAdd(process));
                Assert.False(process.HasExited);
            }

            Assert.True(process.WaitForExit(5000));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }
}
