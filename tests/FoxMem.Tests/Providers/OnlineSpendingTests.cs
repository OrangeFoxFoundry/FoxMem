using FoxMem.Providers;

namespace FoxMem.Tests.Providers;

public sealed class OnlineSpendingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FoxMem.Tests", Guid.NewGuid().ToString("N"));
    private readonly OnlineSpending _spending;

    public OnlineSpendingTests()
    {
        Directory.CreateDirectory(_folder);
        _spending = new OnlineSpending(_folder, TimeProvider.System);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Fact]
    public void AMissingFileCountsAsNothingAndIsNotDamaged()
    {
        Assert.Equal(0m, _spending.ThisMonth);
        Assert.Equal(0m, _spending.Committed);
        Assert.False(_spending.IsDamaged);
    }

    [Fact]
    public void ADamagedFileIsFlaggedInsteadOfCountedAsNothing()
    {
        File.WriteAllText(Path.Combine(_folder, "spending.json"), "{ this is not json");

        Assert.True(_spending.IsDamaged);
        // The real total is unknown, so the guard must ask first rather than assume nothing was spent.
        Assert.Equal(0m, _spending.ThisMonth);
    }

    [Fact]
    public void AReservationCountsTowardsTheCommittedTotalButIsNotSaved()
    {
        _spending.Add(1.00m);
        _spending.Reserve(0.50m);

        Assert.Equal(1.00m, _spending.ThisMonth);
        Assert.Equal(1.50m, _spending.Committed);
    }

    [Fact]
    public void SettlingAReservationReplacesItWithTheRealCost()
    {
        _spending.Add(1.00m);
        var reservation = _spending.Reserve(0.50m);

        _spending.Settle(reservation, 0.20m);

        Assert.Equal(1.20m, _spending.ThisMonth);
        Assert.Equal(1.20m, _spending.Committed);
    }

    [Fact]
    public void ReleasingAReservationChargesNothing()
    {
        var reservation = _spending.Reserve(0.50m);

        _spending.Settle(reservation, 0m);

        Assert.Equal(0m, _spending.ThisMonth);
        Assert.Equal(0m, _spending.Committed);
    }

    [Fact]
    public void AReservationLeftByACrashIsDroppedWhenAFreshInstanceLoads()
    {
        _spending.Add(1.00m);
        _spending.Reserve(0.50m);

        // Reservations live only in memory, so a restart sees just the saved total.
        var afterRestart = new OnlineSpending(_folder, TimeProvider.System);

        Assert.Equal(1.00m, afterRestart.ThisMonth);
        Assert.Equal(1.00m, afterRestart.Committed);
    }
}
