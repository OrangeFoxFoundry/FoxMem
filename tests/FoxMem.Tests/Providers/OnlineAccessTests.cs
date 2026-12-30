using System.Text;
using FoxMem.Core.Models;
using FoxMem.Providers;

namespace FoxMem.Tests.Providers;

public sealed class OnlineAccessTests : IDisposable
{
    private const string Key = "sk-test-not-a-real-key-0123456789-0123456789";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FoxMem.Online", Guid.NewGuid().ToString("N"));

    [Fact]
    public void KeepsKeysEncryptedForTheWindowsAccount()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Keys are only supported on Windows.");
        var access = new OnlineAccess(_folder);
        access.SaveKey(OnlineProvider.OpenAi, $" {Key}\r\n");
        Assert.Equal(Key, new OnlineAccess(_folder).GetKey(OnlineProvider.OpenAi));
        Assert.Null(access.GetKey(OnlineProvider.Anthropic));

        var file = Assert.Single(Directory.GetFiles(_folder));
        var bytes = File.ReadAllBytes(file);
        Assert.DoesNotContain(Key, Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(Key, Encoding.Unicode.GetString(Convert.FromHexString(Encoding.UTF8.GetString(bytes))));

        access.RemoveKey(OnlineProvider.OpenAi);
        Assert.Null(access.GetKey(OnlineProvider.OpenAi));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("sk-ant-api03-abc...wxyz")]
    [InlineData("sk-test-key-with a space in it-0123456789-0123456789")]
    [InlineData("sk-test-key-with\r\nX-Header:injected-0123456789-0123456789")]
    [InlineData("sk-test-key-with-an-accent-é-in-it-0123456789-0123456789")]
    public void RefusesTextThatIsNotAKeyAndKeepsTheOldOne(string text)
    {
        var access = CreateWithoutEncryption(_folder);
        access.SaveKey(OnlineProvider.OpenAi, Key);
        var error = Assert.Throws<InvalidDataException>(() => access.SaveKey(OnlineProvider.OpenAi, text));
        Assert.DoesNotContain("sk-", error.Message);
        Assert.Equal(Key, access.GetKey(OnlineProvider.OpenAi));
    }

    [Theory]
    [InlineData("openai", "sk-ant-api03-not-a-real-key-0123456789-0123456789", false)]
    [InlineData("anthropic", "sk-proj-not-a-real-key-0123456789-0123456789", false)]
    [InlineData("openai", "sk-proj-not-a-real-key-0123456789-0123456789", true)]
    [InlineData("anthropic", "sk-ant-api03-not-a-real-key-0123456789-0123456789", true)]
    // Neither company says that its keys will always start the same way.
    [InlineData("openai", "new-style-not-a-real-key-0123456789-0123456789", true)]
    [InlineData("anthropic", "new-style-not-a-real-key-0123456789-0123456789", true)]
    public void RefusesAnotherProvidersKey(string id, string key, bool accepted)
    {
        var access = CreateWithoutEncryption(_folder);
        var provider = OnlineProvider.Available.Single(p => p.Id == id);
        var error = Record.Exception(() => access.SaveKey(provider, key));
        Assert.Equal(accepted, error is null);
        Assert.Equal(accepted ? key : null, access.GetKey(provider));
        Assert.DoesNotContain(key, error?.Message ?? "");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not hex")]
    [InlineData("00FF00FF")]
    public void TreatsADamagedKeyAsMissing(string contents)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "openai-key.dpapi"), contents);
        Assert.Null(new OnlineAccess(_folder).GetKey(OnlineProvider.OpenAi));
    }

    [Fact]
    public void AlwaysSendingMemoriesIsPerProviderAndEndsWhenTheProviderIsTurnedOff()
    {
        var access = CreateWithoutEncryption(_folder);
        access.SetOn(OnlineProvider.OpenAi, true);
        access.SetOn(OnlineProvider.Anthropic, true);
        Assert.False(access.AlwaysSendsMemories(OnlineProvider.Anthropic));

        access.SetAlwaysSendsMemories(OnlineProvider.Anthropic, true);
        access.SetLimits(new OnlineLimits(25_000));
        Assert.True(CreateWithoutEncryption(_folder).AlwaysSendsMemories(OnlineProvider.Anthropic));
        Assert.False(access.AlwaysSendsMemories(OnlineProvider.OpenAi));

        access.SetOn(OnlineProvider.Anthropic, false);
        access.SetOn(OnlineProvider.Anthropic, true);
        Assert.False(access.AlwaysSendsMemories(OnlineProvider.Anthropic));

        access.SetAlwaysSendsMemories(OnlineProvider.Anthropic, true);
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "damaged");
        Assert.False(access.AlwaysSendsMemories(OnlineProvider.Anthropic));
    }

    [Fact]
    public void EveryProviderIsOffUntilItHasBothASwitchAndAKey()
    {
        var access = CreateWithoutEncryption(_folder);
        Assert.False(access.IsOn(OnlineProvider.OpenAi));
        access.SaveKey(OnlineProvider.OpenAi, Key);
        Assert.False(access.IsReady(OnlineProvider.OpenAi));

        access.SetOn(OnlineProvider.OpenAi, true);
        access.SetOn(OnlineProvider.Anthropic, true);
        Assert.True(access.IsReady(OnlineProvider.OpenAi));
        Assert.False(access.IsReady(OnlineProvider.Anthropic));

        access.SetOn(OnlineProvider.OpenAi, false);
        Assert.False(access.IsReady(OnlineProvider.OpenAi));
        Assert.True(CreateWithoutEncryption(_folder).IsOn(OnlineProvider.Anthropic));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"On\":\"openai\"}")]
    public void DamagedSettingsTurnEverythingOff(string contents)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "settings.json"), contents);
        var access = CreateWithoutEncryption(_folder);
        Assert.False(access.IsOn(OnlineProvider.OpenAi));
        access.SetOn(OnlineProvider.OpenAi, true);
        Assert.True(access.IsOn(OnlineProvider.OpenAi));
    }

    [Fact]
    public void KeepsTheLimitsAndTheSwitchesApart()
    {
        var access = CreateWithoutEncryption(_folder);
        Assert.Equal(new OnlineLimits(50_000, null, true), access.Limits);
        var limits = new OnlineLimits(100_000, 12.5m, false, LongChatMode.Summarise);
        access.SetOn(OnlineProvider.OpenAi, true);
        access.SetLimits(limits);
        Assert.True(access.IsOn(OnlineProvider.OpenAi));
        access.SetOn(OnlineProvider.OpenAi, false);
        Assert.Equal(limits, access.Limits);

        // A damaged limit must not let a chat cost more than the user expects.
        File.WriteAllText(Path.Combine(_folder, "settings.json"), """{"On":[],"SendLimit":9000000,"MonthlyBudget":5}""");
        Assert.Equal(new OnlineLimits(50_000, 5), access.Limits);
        File.WriteAllText(Path.Combine(_folder, "settings.json"), """{"On":[],"SendLimit":25000,"MonthlyBudget":-1}""");
        Assert.Equal(new OnlineLimits(25_000), access.Limits);
    }

    [Fact]
    public void AddsUpSpendingUntilTheMonthEnds()
    {
        var clock = new StubClock(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero));
        var spending = new OnlineSpending(_folder, clock);
        Assert.Equal(0, spending.ThisMonth);
        spending.Add(0.25m);
        spending.Add(0.000375m);
        Assert.Equal(0.250375m, new OnlineSpending(_folder, clock).ThisMonth);

        clock.Now = clock.Now.AddHours(2);
        Assert.Equal(0, spending.ThisMonth);
        spending.Add(1);
        Assert.Equal(1, spending.ThisMonth);

        File.WriteAllText(Path.Combine(_folder, "spending.json"), "damaged");
        Assert.Equal(0, spending.ThisMonth);
    }

    private sealed class StubClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Windows encryption is not available on every system that runs the tests.</summary>
    internal static OnlineAccess CreateWithoutEncryption(string folder) => new(folder, data => data, data => data);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }
}
