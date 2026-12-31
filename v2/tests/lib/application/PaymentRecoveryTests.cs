using Shopper.Application.Catalogue;
using Shopper.Application.Checkout;
using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class PaymentRecoveryTests
{
    [Fact]
    public async Task A_wallet_payment_above_the_new_price_can_be_detached_and_used_once()
    {
        await using var database = await Database.EmptyAsync();
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        paystack.Say("/transaction/verify/", "ongoing");
        await using var worker = await MomoWorker.StartAsync(database, paystack, [.. Enumerable.Repeat(0.3, 60)]);
        var counter = await WebCounter.OpenAsync(database, worker, "Yaw Boateng");
        var cashier = counter.Cashier;
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("momo", 689_000, Phone: "0241234567", Network: "mtn"));
        var line = Assert.Single((await counter.ReadAsync()).Basket.Lines);
        await new Prices(worker.Commands).SetAsync(
            cashier.Context("test"),
            line.ProductId,
            new SetPriceRequest(600_000, "Offer"),
            default
        );
        paystack.Say("/transaction/verify/", "success");
        await Until.TrueAsync(async () => !(await counter.OpenBasketAsync()).Waiting);

        var open = await counter.OpenBasketAsync();
        var tender = Assert.Single(open.Tenders);
        Assert.Equal(MomoStatus.Confirmed, open.StatusOf(tender));
        Assert.Equal(600_000, open.Quote.Totals.Gross);
        await WebCounter.RefusedAsync("TENDER_OVERPAID", () => counter.PayAsync());
        await counter.Charges.RemoveAsync(cashier, tender.Id, default);
        await using var db = await database.Source.OpenConnectionAsync();
        var free = Assert.Single(await MomoPayments.UnusedAsync(db, cashier.Context("test"), default));
        Assert.Equal(tender.Reference, free.Reference);
        await counter.ScanAsync(WebCounter.Milo);
        Assert.Null(await counter.PayAsync(new Payment("momo", 0, Reference: free.Reference)));
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 511_000)));
        Assert.Empty(await MomoPayments.UnusedAsync(db, cashier.Context("test"), default));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM payment"));
    }
}
