using Shopper.Application.Checkout;
using Shopper.Application.Payments;
using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>T02 and T05 for the browser: the server owns the basket, and one charge makes one sale.</summary>
public sealed class BrowserCheckoutTests
{
    [Fact]
    public async Task Pressing_charge_twice_makes_one_sale_with_one_number()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var (charge, cashier) = (counter.Charges, counter.Cashier);
        await counter.ScanAsync(WebCounter.Milo, WebCounter.Milo, WebCounter.Tomatoes);
        var (basket, quote) = await counter.ReadAsync();
        Assert.Equal(2, basket.Lines.Count);
        Assert.Equal(2 * 689_000 + 346_080, quote.Totals.Gross);

        var pay = new Payment("cash", 2_000_000);
        var ids = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => charge.ChargeAsync(cashier, basket.Id, basket.Revision, [pay], default))
        );

        Assert.Equal([basket.Id], ids.OfType<Guid>().Distinct());
        Assert.Equal(
            "BR01-T01-000001|1724000|2000000|276000|-80",
            await database.OneAsync("SELECT concat_ws('|', receipt_number, total, paid, change, cash_rounding) FROM sale")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        await using (var db = await database.Source.OpenConnectionAsync())
        {
            // The day's figures add up to what was taken, the rounding included.
            var day = await new TradingDay(cashier.Register.OrgId, [], Accra.Day(DateTimeOffset.UtcNow)).TotalsAsync(db, default);
            Assert.Equal((1_724_000, -80, 1), (day.Takings, day.Rounding, day.Count));
            Assert.Equal(day.Takings, day.SalesBeforeTax + day.Tax + day.Rounding);
        }
        var (next, _) = await counter.ReadAsync();
        Assert.Empty(next.Lines);
        Assert.NotEqual(basket.Id, next.Id);
    }

    /// <summary>1.236 kg at 28.00 is 34.608. The screen and the card terminal both say 34.61, and the books keep 34.608.</summary>
    [Fact]
    public async Task Weighed_goods_can_be_paid_by_card()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var (charge, cashier) = (counter.Charges, counter.Cashier);
        await counter.ScanAsync(WebCounter.Tomatoes);
        var (basket, _) = await counter.ReadAsync();

        await charge.ChargeAsync(cashier, basket.Id, basket.Revision, [new Payment("card", 346_100, "004512", null)], default);

        Assert.Equal("346080|346080|0", await database.OneAsync("SELECT concat_ws('|', total, paid, change) FROM sale"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    /// <summary>The same goods sold by a browser and by a till's event leave the same totals and the same postings.</summary>
    [Fact]
    public async Task A_browser_basket_prices_exactly_like_the_golden_day()
    {
        await using var database = await Database.BeforeTradingAsync();
        await database.RunAsync("UPDATE cashier_session SET expires_at = now() + interval '1 hour'");
        var session = Guid.Parse(Golden.Data["session"]!["id"]!.GetValue<string>());
        var cashier = new Cashier(Shop.Register, Golden.Id("cashierId"), session, Golden.Proof);
        var golden = Golden.Sales.Single(s => s.Name == "mixed tax classes").Sale;
        var commands = new Shop(database).Commands;
        var checkout = new BrowserCheckout(commands, "test");
        async Task<Basket> Open()
        {
            await using var db = await database.Source.OpenConnectionAsync();
            return (await OpenBasket.ReadAsync(db, cashier, default)).Basket;
        }
        foreach (var line in golden.Lines)
        {
            await checkout.AddAsync(cashier, line.Sku, default);
            var open = await Open();
            await checkout.SetQuantityAsync(cashier, open.Lines[^1].Id, line.Tax.QuantityThousandths, default);
        }
        var basket = await Open();
        var payments = golden.Tenders.Select(t => new Payment(t.Kind, t.Amount, t.ApprovalCode, t.Last4)).ToList();
        var momo = new MomoPayments(
            commands,
            new MomoGateways(new Paystack(new PaystackSettings(null, null, PaystackSettings.Live)))
        );
        await new BrowserCharge(commands, momo, "test").ChargeAsync(cashier, basket.Id, basket.Revision, payments, default);

        Assert.Equal(
            $"{golden.Totals.Gross}|{golden.Totals.Vat}|{golden.Totals.Nhil}|{golden.Total}|{golden.Change}|{golden.CashRounding}",
            await database.OneAsync(
                "SELECT concat_ws('|', payload->'totals'->>'gross', payload->'totals'->>'vat', payload->'totals'->>'nhil', total, change, cash_rounding) FROM sale"
            )
        );
        var expected = Golden.Sales.Single(s => s.Name == "mixed tax classes").Raw["journal"]!.AsArray();
        Assert.Equal(
            expected.Select(l => $"{l!["account"]}|{l["amount"]}").Order(StringComparer.Ordinal),
            (
                await database.RowsAsync(
                    "SELECT concat_ws('|', a.system_key, l.amount) FROM journal_line l JOIN ledger_account a ON a.id = l.account_id"
                )
            ).Order(StringComparer.Ordinal)
        );
    }

    [Fact]
    public async Task A_basket_changed_elsewhere_is_not_charged_blind()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var (charge, cashier) = (counter.Charges, counter.Cashier);
        await counter.ScanAsync(WebCounter.Milo);
        var (seen, _) = await counter.ReadAsync();
        await counter.ScanAsync(WebCounter.Milo);

        async Task<string> Refused(int revision, Payment payment) =>
            (
                await Assert.ThrowsAsync<RuleException>(() => charge.ChargeAsync(cashier, seen.Id, revision, [payment], default))
            ).Code;
        Assert.Equal("BASKET_CHANGED", await Refused(seen.Revision, new Payment("cash", 2_000_000)));
        Assert.Equal("TENDER_INVALID", await Refused(seen.Revision + 1, new Payment("cash", 0)));
        Assert.Equal("TENDER_OVERPAID", await Refused(seen.Revision + 1, new Payment("card", 1_379_000, "004512")));
        Assert.Equal(
            "MOMO_OFF",
            await Refused(seen.Revision + 1, new Payment("momo", 1_378_000, Phone: "0241234567", Network: "mtn"))
        );
        Assert.Equal("PRODUCT_UNKNOWN", (await Assert.ThrowsAsync<RuleException>(() => counter.ScanAsync("nothing"))).Code);
        // A refused charge spends no receipt number.
        Assert.Equal(
            "0|0",
            await database.OneAsync("SELECT concat_ws('|', (SELECT count(*) FROM sale), max(receipt_used)) FROM device")
        );
    }
}
