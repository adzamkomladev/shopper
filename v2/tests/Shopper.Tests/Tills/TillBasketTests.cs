using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>What happens to a part-paid basket when something else changes under it.</summary>
public sealed class TillBasketTests
{
    private const string Milo = "6034000120024";
    private const string Tomatoes = "2000001012369";

    [Fact]
    public async Task A_payment_meant_for_one_basket_never_lands_on_the_next()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var first = await till.Counter.ScanAsync(efua, Milo);
        await till.Counter.HoldAsync(efua, "Blue shirt");
        var second = await till.Counter.ScanAsync(efua, Milo);
        Assert.Equal(first.Revision, second.Revision);
        Assert.Equal("BASKET_CHANGED", await RefusedAsync(() => till.Counter.PayAsync(efua, first, TestTill.Cash(100_000))));
    }

    [Fact]
    public async Task A_price_that_falls_below_what_is_paid_leaves_a_basket_that_can_be_put_right()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var yaw = await till.ReadyAsync("Yaw Boateng", "1357");
        var basket = await till.Counter.ScanAsync(yaw, Milo);
        var card = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 500_000, ApprovalCode: "A12345");
        await till.Counter.PayAsync(yaw, basket, card);
        var change = new SetPriceRequest(400_000, "Offer");
        await till.Till.Client.SetPriceAsync(basket.Quote.Lines[0].Draft.ProductId, change, yaw.Session.Token);
        await till.Till.SyncOnceAsync();

        basket = await till.Counter.ReadAsync(yaw);
        Assert.Equal((100_000, false), (basket.Overpaid, basket.Covered));
        Assert.Equal(0, basket.Due(TenderKinds.Cash).Balance);
        Assert.Equal("TENDER_OVERPAID", await RefusedAsync(() => till.Counter.PayAsync(yaw, basket, null)));
        // More goods make it right, and so does taking the payment off.
        var more = await till.Counter.ScanAsync(yaw, Tomatoes);
        Assert.Equal((0, 246_080), (more.Overpaid, more.Due(TenderKinds.Card).Balance));
        basket = await till.Counter.RemoveTenderAsync(yaw, card.Id);
        Assert.Equal(746_080, basket.Due(TenderKinds.Card).Balance);
    }

    /// <summary>68.89 by card leaves a pesewa, which this shop's rounding makes no cash at all. The box refuses such a sale.</summary>
    [Fact]
    public async Task A_payment_of_nothing_never_finishes_a_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(efua, Milo);
        var card = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 688_900, ApprovalCode: "A12345");
        basket = (await till.Counter.PayAsync(efua, basket, card)).Basket;
        Assert.Equal(0, basket.Due(TenderKinds.Cash).Balance);
        Assert.Equal("TENDER_INVALID", await RefusedAsync(() => till.Counter.PayAsync(efua, basket, TestTill.Cash(0))));
        var rest = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 100, ApprovalCode: "A12346");
        Assert.NotNull((await till.Counter.PayAsync(efua, basket, rest)).Receipt);
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
    }

    [Fact]
    public async Task Credit_set_aside_over_an_hour_ago_is_asked_for_again_before_it_pays()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await till.Counter.AttachAsync(efua, esi.Id);
        var basket = await till.Counter.ScanAsync(efua, Milo);
        basket = (await till.Counter.PayOnAccountAsync(efua, basket, TenderKinds.Credit, 400_000)).Basket;
        await AgeAsync();
        basket = await till.Counter.ReadAsync(efua);
        await database.RunAsync("UPDATE customer SET credit_limit = 0 WHERE phone LIKE '%244111222'");
        // The server gave the money away meanwhile, so the sale waits for another way to pay.
        Assert.Equal("NOT_ELIGIBLE", await RefusedAsync(() => till.Counter.PayAsync(efua, basket, TestTill.Cash(289_000))));
        await database.RunAsync("UPDATE customer SET credit_limit = 20000000 WHERE phone LIKE '%244111222'");
        Assert.NotNull((await till.Counter.PayAsync(efua, basket, TestTill.Cash(289_000))).Receipt);
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));

        async Task AgeAsync()
        {
            await database.RunAsync("UPDATE account_hold SET created_at = created_at - interval '61 minutes'");
            await till.Till.Store.WriteAsync(db =>
                TestTill.Rows(db, "UPDATE sale_draft_tender SET created_at = '2026-01-01T00:00:00.000Z'")
            );
        }
    }

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
