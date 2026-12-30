using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FoxMem.Core.Models;

namespace FoxMem.Providers;

/// <summary>
/// The user's API keys and switches for online models. These are files outside the database, so backups never contain
/// a key and restoring one cannot turn a provider on. The launcher saves keys and the API reads them.
/// </summary>
public sealed class OnlineAccess
{
    private readonly string _folder;
    private readonly Func<byte[], byte[]> _encrypt;
    private readonly Func<byte[], byte[]> _decrypt;
    private readonly Lock _lock = new();

    public OnlineAccess(string folder) : this(folder, EncryptForWindowsAccount, DecryptForWindowsAccount)
    {
    }

    internal OnlineAccess(string folder, Func<byte[], byte[]> encrypt, Func<byte[], byte[]> decrypt)
    {
        _folder = folder;
        _encrypt = encrypt;
        _decrypt = decrypt;
    }

    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxMem", "Online");

    private string SettingsPath => Path.Combine(_folder, "settings.json");

    /// <summary>Whether chats may be sent to this provider.</summary>
    public bool IsReady(OnlineProvider provider) => IsOn(provider) && GetKey(provider) is not null;

    /// <summary>Returns null if there is no key, or if this account cannot read it.</summary>
    public string? GetKey(OnlineProvider provider)
    {
        try
        {
            var key = Encoding.Unicode.GetString(_decrypt(Convert.FromHexString(File.ReadAllText(KeyPath(provider)).Trim())));
            return IsPlausible(key) ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or FormatException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public void SaveKey(OnlineProvider provider, string key)
    {
        key = key.Trim();
        if (!IsPlausible(key))
        {
            throw new InvalidDataException("That isn't a whole API key. Provider websites only show the " +
                "full key once, when you create it. If you can't copy it now, create a new one.");
        }

        // The boxes are next to each other, and using a key sends it to that box's provider.
        if (key.StartsWith("sk-", StringComparison.Ordinal) &&
            key.StartsWith("sk-ant-", StringComparison.Ordinal) != (provider == OnlineProvider.Anthropic))
        {
            throw new InvalidDataException($"That looks like another provider's key, not one from {provider.Name}. " +
                "Nothing was saved.");
        }

        Write(KeyPath(provider), Convert.ToHexString(_encrypt(Encoding.Unicode.GetBytes(key))));
    }

    public void RemoveKey(OnlineProvider provider)
    {
        if (Directory.Exists(_folder))
        {
            File.Delete(KeyPath(provider));
        }
    }

    public bool IsOn(OnlineProvider provider) => ReadSettings().On.Contains(provider.Id);

    public void SetOn(OnlineProvider provider, bool isOn) => Change(settings =>
    {
        var others = settings.On.Where(id => id != provider.Id);
        return settings with
        {
            On = isOn ? [.. others, provider.Id] : [.. others],
            // Turning the provider on again later must not bring this back without a new warning.
            AlwaysMemories = isOn ? settings.AlwaysMemories : Without(settings.AlwaysMemories, provider)
        };
    });

    /// <summary>
    /// Whether the user chose to send memories with every chat to this provider, without asking. Restoring a backup
    /// cannot turn this on.
    /// </summary>
    public bool AlwaysSendsMemories(OnlineProvider provider) => ReadSettings() is var settings &&
        settings.On.Contains(provider.Id) && settings.AlwaysMemories?.Contains(provider.Id) == true;

    public void SetAlwaysSendsMemories(OnlineProvider provider, bool always) => Change(settings =>
    {
        var others = Without(settings.AlwaysMemories, provider);
        return settings with { AlwaysMemories = always ? [.. others, provider.Id] : others };
    });

    private static string[] Without(string[]? ids, OnlineProvider provider) =>
        [.. (ids ?? []).Where(id => id != provider.Id)];

    public OnlineLimits Limits
    {
        get
        {
            var saved = ReadSettings();
            var limits = new OnlineLimits();
            limits = limits with { SendTokens = saved.SendLimit ?? limits.SendTokens };
            limits = limits.IsValid ? limits : new OnlineLimits();
            var budgeted = limits with { MonthlyBudget = saved.MonthlyBudget };
            return (budgeted.IsValid ? budgeted : limits) with
            {
                ReuseMessages = saved.ReuseMessages ?? limits.ReuseMessages,
                LongChats = saved.LongChats ?? limits.LongChats
            };
        }
    }

    public void SetLimits(OnlineLimits limits) => Change(settings => settings with
    {
        SendLimit = limits.SendTokens,
        MonthlyBudget = limits.MonthlyBudget,
        ReuseMessages = limits.ReuseMessages,
        LongChats = limits.LongChats
    });

    private void Change(Func<Settings, Settings> change)
    {
        lock (_lock)
        {
            Write(SettingsPath, JsonSerializer.Serialize(change(ReadSettings())));
        }
    }

    // Real keys are longer than this. Provider websites list a shortened copy of each key, which does not work.
    // This also keeps out line breaks, which are not allowed in a request header.
    private static bool IsPlausible(string key) =>
        key.Length is >= 40 and <= 512 && key.All(c => c is > ' ' and <= '~');

    private string KeyPath(OnlineProvider provider) => Path.Combine(_folder, provider.Id + "-key.dpapi");

    private Settings ReadSettings()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) is { On: not null } settings
                ? settings : new Settings([]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Damaged settings must never leave a provider on.
            return new Settings([]);
        }
    }

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, true);
    }

    private static byte[] EncryptForWindowsAccount(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException("Online models are only available on Windows.");

    private static byte[] DecryptForWindowsAccount(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser)
        : throw new PlatformNotSupportedException("Online models are only available on Windows.");

    private sealed record Settings(string[] On, int? SendLimit = null, decimal? MonthlyBudget = null,
        bool? ReuseMessages = null, LongChatMode? LongChats = null, string[]? AlwaysMemories = null);
}
