using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>A sale returned in parts gives and takes back exactly what one whole return would.</summary>
public sealed class RefundPartsTests : RefundShop
{
    /// <summary>A third each time is 3.996, 3.996 and 4.008. Rounded alone they would come to a pesewa more than was paid.</summary>
    [Fact]
    public async Task A_wallet_gets_back_exactly_what_it_paid_however_the_goods_return()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Tenders.Any(t => t.Kind == TenderKinds.Momo)).Sale;
        foreach (var quantity in (int[])[333, 333, 334])
            await AcceptAsync(
                Build(await SoldAsync(sale.Id), sale.Lines[0].Id, quantity, new RefundTender(TenderKinds.Momo, "0241234567"))
            );
        Assert.Equal("120000", await Database.OneAsync("SELECT sum(amount) FROM payment_refund"));
    }

    /// <summary>v1 rounded each part alone, so two thirds had cost 4.00 each. The last one is what is left, not 4.01.</summary>
    [Fact]
    public async Task The_last_part_goes_back_after_v1_rounded_the_others_up()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Tenders.Any(t => t.Kind == TenderKinds.Momo)).Sale;
        foreach (var quantity in (int[])[333, 333, 334])
        {
            await AcceptAsync(
                Build(await SoldAsync(sale.Id), sale.Lines[0].Id, quantity, new RefundTender(TenderKinds.Momo, "0241234567"))
            );
            if (quantity == 333)
                await Database.RunAsync("UPDATE payment_refund SET amount = 40000");
        }
        Assert.Equal("120000", await Database.OneAsync("SELECT sum(amount) FROM payment_refund"));
    }

    /// <summary>The parts of a sale take back the points the whole would, though each part alone earned less than one.</summary>
    [Fact]
    public async Task Points_earned_go_back_in_full_however_small_the_parts()
    {
        var sale = Accounts
            .Sales.First(s => s.Sale.Customer is not null && s.Sale.Lines[0].Tax.QuantityThousandths == 1_000)
            .Sale;
        var earned = int.Parse(
            await Database.OneAsync(
                $"SELECT coalesce(sum(points), 0) FROM loyalty_entry WHERE sale_id = '{sale.Id}' AND reason = 'earn'"
            )
        );
        Assert.True(earned > 0);
        var parts = 0;
        foreach (var line in sale.Lines)
            for (var left = line.Tax.QuantityThousandths; left > 0; parts++)
            {
                var some = Math.Min(left, line.Tax.QuantityThousandths / 7 + 1);
                await AcceptAsync(Build(await SoldAsync(sale.Id), line.Id, some, new RefundTender(TenderKinds.Cash)));
                left -= some;
            }
        Assert.True(parts > 1);
        Assert.Equal(
            $"{-earned}",
            await Database.OneAsync(
                $"SELECT sum(points) FROM loyalty_entry WHERE sale_id = '{sale.Id}' AND reason = 'reverse' AND points < 0"
            )
        );
        Assert.Equal("0", await Database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }
}
