using Shopper.Application.Checkout;
using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>T02 and T05 for the browser: the server owns the basket, and one charge makes one sale.</summary>
public sealed class BrowserCheckoutTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Pressing_charge_twice_makes_one_sale_with_one_number()
    {
        await using var database = await Database.EmptyAsync();
        var (checkout, charge, cashier) = await StartAsync(database);
        await checkout.AddAsync(cashier, Milo, default);
        await checkout.AddAsync(cashier, Milo, default);
        // 1.236 kg of tomatoes from the counter scale.
        await checkout.AddAsync(cashier, "2000001012369", default);
        var (basket, quote) = await ReadAsync(database, cashier);
        Assert.Equal(2, basket.Lines.Count);
        Assert.Equal(2 * 689_000 + 346_080, quote.Totals.Gross);

        var pay = new Payment("cash", 2_000_000);
        var ids = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => charge.ChargeAsync(cashier, basket.Id, basket.Revision, [pay], default))
        );

        Assert.Equal([basket.Id], ids.Distinct());
        Assert.Equal(
            "BR01-T01-000001|1724000|2000000|276000|-80",
            await database.OneAsync("SELECT concat_ws('|', receipt_number, total, paid, change, cash_rounding) FROM sale")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        await using (var db = await database.Source.OpenConnectionAsync())
        {
            // The day's figures add up to what was taken, the rounding included.
            var day = await SalesToday.TotalsAsync(db, cashier.Register.OrgId, default);
            Assert.Equal((1_724_000, -80, 1), (day.Takings, day.Rounding, day.Count));
            Assert.Equal(day.Takings, day.SalesBeforeTax + day.Tax + day.Rounding);
        }
        var (next, _) = await ReadAsync(database, cashier);
        Assert.Empty(next.Lines);
        Assert.NotEqual(basket.Id, next.Id);
    }

    /// <summary>1.236 kg at 28.00 is 34.608. The screen and the card terminal both say 34.61, and the books keep 34.608.</summary>
    [Fact]
    public async Task Weighed_goods_can_be_paid_by_card()
    {
        await using var database = await Database.EmptyAsync();
        var (checkout, charge, cashier) = await StartAsync(database);
        await checkout.AddAsync(cashier, "2000001012369", default);
        var (basket, _) = await ReadAsync(database, cashier);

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
        foreach (var line in golden.Lines)
        {
            await checkout.AddAsync(cashier, line.Sku, default);
            var (open, _) = await ReadAsync(database, cashier);
            await checkout.SetQuantityAsync(cashier, open.Lines[^1].Id, line.Tax.QuantityThousandths, default);
        }
        var (basket, _) = await ReadAsync(database, cashier);
        var payments = golden.Tenders.Select(t => new Payment(t.Kind, t.Amount, t.ApprovalCode, t.Last4)).ToList();
        await new BrowserCharge(commands, "test").ChargeAsync(cashier, basket.Id, basket.Revision, payments, default);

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
        var (checkout, charge, cashier) = await StartAsync(database);
        await checkout.AddAsync(cashier, Milo, default);
        var (seen, _) = await ReadAsync(database, cashier);
        await checkout.AddAsync(cashier, Milo, default);

        async Task<string> Refused(int revision, Payment payment) =>
            (
                await Assert.ThrowsAsync<RuleException>(() => charge.ChargeAsync(cashier, seen.Id, revision, [payment], default))
            ).Code;
        Assert.Equal("BASKET_CHANGED", await Refused(seen.Revision, new Payment("cash", 2_000_000)));
        Assert.Equal("TENDER_INSUFFICIENT", await Refused(seen.Revision + 1, new Payment("cash", 10_000)));
        Assert.Equal("NOT_SUPPORTED_YET", await Refused(seen.Revision + 1, new Payment("momo", 1_378_000)));
        Assert.Equal(
            "PRODUCT_UNKNOWN",
            (await Assert.ThrowsAsync<RuleException>(() => checkout.AddAsync(cashier, "nothing", default))).Code
        );
        // A refused charge spends no receipt number.
        Assert.Equal(
            "0|0",
            await database.OneAsync("SELECT concat_ws('|', (SELECT count(*) FROM sale), max(receipt_used)) FROM device")
        );
    }

    private static async Task<(BrowserCheckout, BrowserCharge, Cashier)> StartAsync(Database database)
    {
        var (shop, register) = await DemoRegister.CreateAsync(database, browser: true);
        var session = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        var cashier = new Cashier(register.Scope, session.UserId, session.Id, session.Token);
        return (new BrowserCheckout(shop.Commands, "test"), new BrowserCharge(shop.Commands, "test"), cashier);
    }

    private static async Task<(Basket Basket, Quote Quote)> ReadAsync(Database database, Cashier cashier)
    {
        await using var db = await database.Source.OpenConnectionAsync();
        var (basket, quote, _) = await Basket.ReadAsync(db, cashier, default);
        return (basket, quote);
    }
}
