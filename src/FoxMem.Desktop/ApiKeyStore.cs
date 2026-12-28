using System.Security.Cryptography;
using System.Text;
using FoxMem.Launcher;

namespace FoxMem.Desktop;

/// <summary>Keeps the API key encrypted for the current Windows account.</summary>
internal static class ApiKeyStore
{
    public static string GetOrCreate()
    {
        var current = Path.Combine(LauncherSettings.Folder, "api-key.dpapi");
        var legacy = Path.Combine(LauncherSettings.Local, "Engram", "Launcher", "api-key.dpapi");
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

        Directory.CreateDirectory(LauncherSettings.Folder);
        var encrypted = ProtectedData.Protect(Encoding.Unicode.GetBytes(value), null, DataProtectionScope.CurrentUser);
        File.WriteAllText(current + ".tmp", Convert.ToHexString(encrypted));
        File.Move(current + ".tmp", current);
        return value;
    }
}
