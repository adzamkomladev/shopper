using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class TradingDayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_twenty_sales_count_on_the_day_they_happened_even_if_the_books_locked_before_sync(bool locked)
    {
        await using var database = await Database.BeforeTradingAsync();
        if (locked)
            await database.RunAsync("UPDATE org SET ledger_locked_through = '2026-10-15'");
        var shop = new Shop(database);
        foreach (var sale in Golden.Sales)
            await shop.AcceptAsync(sale);
        await using var db = await database.Source.OpenConnectionAsync();
        var day = Accra.Day(Golden.At);
        var report = new TradingDay(Shop.Register.OrgId, [], day);
        var totals = await report.TotalsAsync(db, default);
        // v1's last sale is fully discounted. It moved stock, with no money to post.
        Assert.Equal(20, totals.Count);
        Assert.Equal(19, int.Parse(await database.OneAsync("SELECT count(*) FROM journal_entry")));
        Assert.Equal(1_973_500, totals.Takings);
        Assert.Equal(1_694_502, totals.SalesBeforeTax);
        Assert.Equal(278_898, totals.Tax);
        Assert.Equal(100, totals.Rounding);
        Assert.Equal(0, totals.PaidWithPoints);
        Assert.Equal(20, (await report.RowsAsync(db, 100, default)).Count);
        foreach (var adjacent in new[] { day.AddDays(-1), day.AddDays(1) })
        {
            var empty = new TradingDay(Shop.Register.OrgId, [], adjacent);
            Assert.Empty(await empty.RowsAsync(db, 100, default));
            Assert.Equal(new DayTotals(0, 0, 0, 0, 0, 0), await empty.TotalsAsync(db, default));
        }
    }
}
