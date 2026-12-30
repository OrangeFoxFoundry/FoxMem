using System.Net;
using System.Security.Cryptography;
using FoxMem.Launcher;
using Velopack;

namespace FoxMem.Desktop;

// Inside this namespace, the plain name would mean FoxMem.Application.
using Application = System.Windows.Forms.Application;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        using var instance = new Mutex(true, @"Local\OrangeFoxFoundry.FoxMem.Desktop", out var first);
        if (args is ["--smoke-test"])
        {
            return first ? SmokeTestAsync().GetAwaiter().GetResult() : 2;
        }

        ApplicationConfiguration.Initialize();
        if (!first)
        {
            MessageBox.Show("FoxMem is already running. Open it from the taskbar.", "FoxMem");
            return 0;
        }

        try
        {
            using var window = new Launcher();
            Application.Run(window);
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Could not open FoxMem", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static async Task<int> SmokeTestAsync()
    {
        try
        {
            var folder = Directory.CreateTempSubdirectory("FoxMem-Test-");
            try
            {
                using var services = new LocalServices();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var database = Path.Combine(folder.FullName, "test.db");
                var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                await services.StartAsync(new LauncherSettings(), key, _ => { }, timeout.Token, folder.FullName);
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                foreach (var url in new[]
                {
                    "http://127.0.0.1:5000/api/memories", LocalServices.Home, LocalServices.Home + "app.css",
                    LocalServices.Home + "backup/file", LocalServices.Home + "_blazor/negotiate"
                })
                {
                    using var denied = await client.GetAsync(url, timeout.Token);
                    if (denied.StatusCode != HttpStatusCode.Unauthorized)
                    {
                        Console.Error.WriteLine($"{url} did not ask for sign-in.");
                        return 3;
                    }
                }

                // The client keeps the cookie from the link, as a browser would.
                var link = await services.CreateLinkAsync("", timeout.Token);
                foreach (var url in new[] { link, LocalServices.Home, LocalServices.Home + "app.css" })
                {
                    using var allowed = await client.GetAsync(url, timeout.Token);
                    allowed.EnsureSuccessStatusCode();
                }

                // The cookie alone must not download a backup. That needs a ticket from the signed-in app.
                using var backup = await client.GetAsync(LocalServices.Home + "backup/file", timeout.Token);
                if (backup.StatusCode != HttpStatusCode.Forbidden)
                {
                    Console.Error.WriteLine("The backup download did not ask for a ticket.");
                    return 3;
                }

                using var other = new HttpClient(new HttpClientHandler { UseProxy = false });
                using var reused = await other.GetAsync(link, timeout.Token);
                return File.Exists(database) && reused.StatusCode == HttpStatusCode.Unauthorized ? 0 : 3;
            }
            finally
            {
                folder.Delete(true);
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
