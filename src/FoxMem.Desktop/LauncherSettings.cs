using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxMem.ModelManagement;

namespace FoxMem.Desktop;

internal sealed record LauncherSettings
{
    public bool CheckOnStartup { get; init; } = true;
    public bool StartModels { get; init; }
    public bool Learn { get; init; }
    /// <summary>The user chose to browse memories without setting up chat.</summary>
    public bool BrowseOnly { get; init; }
    public string Server { get; init; } = Environment.GetEnvironmentVariable("FOXMEM_LLAMA_SERVER") ?? "";
    public string Chat { get; init; } = Environment.GetEnvironmentVariable("FOXMEM_CHAT_MODEL") ?? "";
    public string Embeddings { get; init; } = Environment.GetEnvironmentVariable("FOXMEM_EMBEDDING_MODEL") ?? "";

    /// <summary>The build that the installer includes. It is missing when FoxMem runs from source.</summary>
    public static string IncludedServer { get; } = Path.Combine(AppContext.BaseDirectory, "Engine", "llama-server.exe");
    // The saved paths stay blank unless the user picks a file, so updates always use the build they include.
    [JsonIgnore]
    public string ServerPath => string.IsNullOrWhiteSpace(Server) ? IncludedServer : Server;
    [JsonIgnore]
    public string EmbeddingsPath => string.IsNullOrWhiteSpace(Embeddings) ? EmbeddingModel.DefaultPath : Embeddings;
    [JsonIgnore]
    public bool NeedsSetup => File.Exists(IncludedServer) && !(File.Exists(ServerPath) && File.Exists(EmbeddingsPath));

    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Folder = Path.Combine(Local, "FoxMem", "Launcher");
    private static readonly string SettingsFile = Path.Combine(Folder, "desktop.local.json");

    public static LauncherSettings Load()
    {
        if (!File.Exists(SettingsFile))
        {
            return new LauncherSettings();
        }

        return JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(SettingsFile))
            ?? throw new InvalidDataException("The launcher settings are empty.");
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(SettingsFile + ".tmp", JsonSerializer.Serialize(this));
        File.Move(SettingsFile + ".tmp", SettingsFile, true);
    }

    public static string GetApiKey()
    {
        var current = Path.Combine(Folder, "api-key.dpapi");
        var legacy = Path.Combine(Local, "Engram", "Launcher", "api-key.dpapi");
        var path = File.Exists(current) ? current : legacy;

        // Match the Windows PowerShell launcher's ConvertFrom-SecureString format.
        if (File.Exists(path))
        {
            var bytes = Convert.FromHexString(File.ReadAllText(path).Trim());
            var key = Encoding.Unicode.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
            if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
            {
                throw new InvalidDataException("The saved API key is invalid. Check your Windows account.");
            }

            return key;
        }

        var value = new[] { "FoxMem__ApiKey", "FoxMemWeb__ApiKey" }
            .Select(Environment.GetEnvironmentVariable)
            .FirstOrDefault(key => !string.IsNullOrWhiteSpace(key) && key.Length >= 32)
            ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        Directory.CreateDirectory(Folder);
        var encrypted = ProtectedData.Protect(Encoding.Unicode.GetBytes(value), null, DataProtectionScope.CurrentUser);
        File.WriteAllText(current + ".tmp", Convert.ToHexString(encrypted));
        File.Move(current + ".tmp", current);
        return value;
    }
}
