using System.Globalization;
using System.Text.Json;

namespace FoxMem.Providers;

/// <summary>
/// Adds up what online chats are estimated to cost each month. This is a file outside the database, so deleting a chat
/// or restoring a backup does not change the total.
/// </summary>
public sealed class OnlineSpending(string folder, TimeProvider clock)
{
    private readonly Lock _lock = new();

    private string FilePath => Path.Combine(folder, "spending.json");
    private string Month => clock.GetLocalNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>The total so far this month, in US dollars.</summary>
    public decimal ThisMonth
    {
        get
        {
            lock (_lock)
            {
                return Read();
            }
        }
    }

    public void Add(decimal dollars)
    {
        lock (_lock)
        {
            var total = Read() + dollars;
            Directory.CreateDirectory(folder);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(new Record(Month, total)));
            File.Move(FilePath + ".tmp", FilePath, true);
        }
    }

    private decimal Read()
    {
        try
        {
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(FilePath)) is { Dollars: >= 0 } saved &&
                saved.Month == Month ? saved.Dollars : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return 0;
        }
    }

    private sealed record Record(string Month, decimal Dollars);
}
