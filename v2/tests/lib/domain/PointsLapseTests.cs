using Shopper.Domain.Customers;

namespace Shopper.Tests.Rules;

public sealed class PointsLapseTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid Lot = Guid.CreateVersion7();

    private static PointsLine Line(string reason, int points, int day) =>
        new(reason == "earn" ? Lot : Guid.CreateVersion7(), reason, points, Start.AddDays(day), null);

    /// <summary>All 100 were spent before their day, so none lapsed on it. A refund then gives them back to keep.</summary>
    [Fact]
    public void Points_given_back_after_their_day_do_not_lapse_at_once()
    {
        PointsLine[] spent = [Line("earn", 100, 0), Line("redeem", -100, 5)];
        Assert.Empty(AccountDates.LiveLots([.. spent, Line("reverse", 100, 40)], 30));
        // Given back in time, they lapse with the rest of what was earned that day.
        Assert.Equal(100, Assert.Single(AccountDates.LiveLots([.. spent, Line("reverse", 100, 20)], 30)).Left);
    }

    [Fact]
    public void Only_what_was_unspent_on_the_day_lapses()
    {
        PointsLine[] lines = [Line("earn", 100, 0), Line("redeem", -60, 5), Line("reverse", 60, 40)];
        Assert.Equal(40, Assert.Single(AccountDates.LiveLots(lines, 30)).Left);
    }
}
