using Shopper.Desktop.Stock;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A shelf counted before this till moved its goods is counted again. Every other line stands.</summary>
public sealed class StockCountGuardTests
{
    [Theory]
    [InlineData("sold")]
    [InlineData("returned")]
    [InlineData("received")]
    public async Task A_line_counted_before_its_goods_moved_is_refused_until_it_is_counted_again(string how)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var milo = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        var tomato = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'TOMATO'"));
        await box.KillAsync();
        var stock = till.Till.Stock;
        // What happened before the count does not touch it.
        var sale = await till.SellAsync(manager, WebCounter.Milo, 700_000);
        await stock.ReceiveAsync(manager, [(milo, 5_000)]);
        var (before, _) = await stock.MarkAsync(new Dictionary<Guid, StockMark>());
        var counted = new Dictionary<Guid, StockMark> { [milo] = before, [tomato] = before };
        Assert.Empty((await stock.MarkAsync(counted)).Moved);

        await MoveAsync();

        var (after, moved) = await stock.MarkAsync(counted);
        Assert.Equal([milo], moved);
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            stock.CountAsync(manager, [(tomato, 2_500), (milo, 10_000)], counted)
        );
        Assert.Equal("COUNT_STALE", refused.Code);
        Assert.Equal($"Milo tin 400 g was {how} after you counted it. Count it again.", refused.Message);
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM stock_document WHERE kind = 'count'"));

        // Only the moved line needs a new count: the other keeps its first mark.
        counted[milo] = after;
        await stock.CountAsync(manager, [(tomato, 2_500), (milo, 8_000)], counted);
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM stock_document WHERE kind = 'count'"));

        async Task MoveAsync()
        {
            if (how == "sold")
                await till.SellAsync(manager, WebCounter.Milo, 700_000);
            else if (how == "received")
                await stock.ReceiveAsync(manager, [(milo, 12_000)]);
            else
            {
                var found = await till.Till.Returns.OpenAsync(sale.Receipt!.SaleId);
                var line = found.Sold.Sale.Lines.Single().Id;
                await till.Till.Returns.RefundAsync(
                    manager,
                    found,
                    new(Guid.CreateVersion7(), [new(line, 1_000)], TenderKinds.Cash, "Dented")
                );
            }
        }
    }
}
