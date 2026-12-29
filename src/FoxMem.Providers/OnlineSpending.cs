using System.Globalization;
using System.Text.Json;

namespace FoxMem.Providers;

/// <summary>
/// Adds up what online chats are estimated to cost each month. This is a file outside the database, so deleting a chat
/// or restoring a backup does not change the total. Costs are reserved before a reply is sent and replaced with the
/// real cost when it ends, so several chats sent together cannot all slip under the budget. Reservations are kept only
/// in memory, so a crash drops them, which is safe: no money is spent that the provider does not also charge for.
/// </summary>
public sealed class OnlineSpending(string folder, TimeProvider clock)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, decimal> _reservations = [];

    private string FilePath => Path.Combine(folder, "spending.json");
    private string Month => clock.GetLocalNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>The total saved so far this month, in US dollars. Does not include reservations still in flight.</summary>
    public decimal ThisMonth
    {
        get
        {
            lock (_lock)
            {
                return Read().Dollars;
            }
        }
    }

    /// <summary>The saved total plus everything reserved for replies that have not ended yet.</summary>
    public decimal Committed
    {
        get
        {
            lock (_lock)
            {
                var reserved = 0m;
                foreach (var reservation in _reservations.Values)
                {
                    reserved += reservation;
                }

                return Read().Dollars + reserved;
            }
        }
    }

    /// <summary>True when the file is there but could not be read, so the real total is unknown and must be queried.</summary>
    public bool IsDamaged
    {
        get
        {
            lock (_lock)
            {
                return Read().Damaged;
            }
        }
    }

    /// <summary>Holds an estimated cost aside until the reply ends. Pass the returned id to <see cref="Settle"/>.</summary>
    public Guid Reserve(decimal estimate)
    {
        var id = Guid.NewGuid();
        lock (_lock)
        {
            _reservations[id] = Math.Max(0, estimate);
        }

        return id;
    }

    /// <summary>Drops the reservation and adds the reply's real cost to the saved total.</summary>
    public void Settle(Guid reservation, decimal cost)
    {
        lock (_lock)
        {
            _reservations.Remove(reservation);
            Write(cost);
        }
    }

    public void Add(decimal dollars)
    {
        lock (_lock)
        {
            Write(dollars);
        }
    }

    private void Write(decimal dollars)
    {
        var total = Read().Dollars + Math.Max(0, dollars);
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(new Record(Month, total)));
        File.Move(FilePath + ".tmp", FilePath, true);
    }

    private Reading Read()
    {
        // A missing file is normal: nothing has been spent yet this month.
        if (!File.Exists(FilePath))
        {
            return new Reading(0, false);
        }

        try
        {
            // A file from an earlier month starts this month at zero. A negative or absent total is damage.
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(FilePath)) is { Dollars: >= 0 } saved
                ? new Reading(saved.Month == Month ? saved.Dollars : 0, false)
                : new Reading(0, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Reading(0, true);
        }
    }

    private sealed record Record(string Month, decimal Dollars);

    private readonly record struct Reading(decimal Dollars, bool Damaged);
}
