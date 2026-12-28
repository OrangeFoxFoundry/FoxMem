using System.Security.Cryptography;
using FoxMem.Launcher;
using Velopack;

namespace FoxMem.Desktop;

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
                using var css = await client.GetAsync(LocalServices.Home + "app.css", timeout.Token);
                css.EnsureSuccessStatusCode();
                using var denied = await client.GetAsync("http://127.0.0.1:5000/api/memories", timeout.Token);
                return File.Exists(database) && (int)denied.StatusCode == 401 ? 0 : 3;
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
