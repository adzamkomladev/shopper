using Shopper.Application.Checkout;
using Shopper.Application.Reports;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Paying in parts, on account, in points and by MoMo in the browser, and putting a sale aside.</summary>
public sealed class CounterTests
{
    /// <summary>Two Milo at 68.90. 100 points at 1 pesewa each pay 1.00, 50.00 goes on account, and cash covers the rest.</summary>
    [Fact]
    public async Task One_sale_is_paid_with_points_on_account_and_in_cash()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var customer = await counter.CustomerAsync(limit: 1_000_000, points: 100);
        await counter.ScanAsync(WebCounter.Milo, WebCounter.Milo);

        Assert.Null(await counter.PayAsync(new Payment("loyalty", 0, Points: 100)));
        Assert.Null(await counter.PayAsync(new Payment("credit", 500_000)));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM account_hold WHERE status = 'held'"));
        var sale = await counter.PayAsync(new Payment("cash", 1_000_000));

        Assert.Equal(
            "1378000|1510000|132000",
            await database.OneAsync(
                $"SELECT concat_ws('|', total, paid, change) FROM sale WHERE id = '{sale}' AND customer_id = '{customer}'"
            )
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM account_hold WHERE status = 'held'"));
        Assert.Equal("500000", await database.OneAsync("SELECT sum(amount) FROM credit_entry"));
        Assert.Equal("-100", await database.OneAsync("SELECT sum(points) FROM loyalty_entry WHERE reason = 'redeem'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Null((await counter.ReadAsync()).Basket.CustomerId);
        await using var db = await database.Source.OpenConnectionAsync();
        var today = await new TradingDay(counter.Cashier.OrgId, [], Accra.Day(DateTimeOffset.UtcNow)).TotalsAsync(db, default);
        Assert.Equal((1_368_000, 10_000), (today.Takings, today.PaidWithPoints));
        Assert.Equal(today.Takings, today.SalesBeforeTax + today.Tax + today.Rounding - today.PaidWithPoints);
    }

    [Fact]
    public async Task What_a_payment_set_aside_is_free_again_once_it_is_taken_off()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.CustomerAsync(limit: 600_000);
        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("CREDIT_LIMIT", () => counter.PayAsync(new Payment("credit", 610_000)));
        await counter.PayAsync(new Payment("credit", 600_000));
        await WebCounter.RefusedAsync("TENDER_ACTIVE", () => counter.People.AttachAsync(counter.Cashier, null, default));
        await WebCounter.RefusedAsync("TENDER_ACTIVE", () => counter.People.HoldAsync(counter.Cashier, null, default));
        await WebCounter.RefusedAsync("TENDER_ACTIVE", () => counter.Checkout.ClearAsync(counter.Cashier, default));

        var tender = Assert.Single((await counter.ReadAsync()).Basket.Tenders);
        await counter.Charges.RemoveAsync(counter.Cashier, tender.Id, default);

        Assert.Equal(600_000, (await counter.OpenBasketAsync()).Account!.Available);
        Assert.Empty((await counter.ReadAsync()).Basket.Tenders);
        await counter.Checkout.ClearAsync(counter.Cashier, default);
    }

    /// <summary>The basket sat for over an hour, and meanwhile the credit it had set aside was spent elsewhere.</summary>
    [Fact]
    public async Task A_basket_left_too_long_cannot_spend_credit_that_is_gone()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var customer = await counter.CustomerAsync(limit: 500_000);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("credit", 500_000));
        await database.RunAsync(
            $"""
            UPDATE account_hold SET created_at = now() - interval '61 minutes';
            INSERT INTO credit_entry (id, org_id, customer_id, kind, amount, reason, occurred_at)
            VALUES (uuidv7(), '{counter.Cashier.OrgId}', '{customer}', 'transfer', 400000, 'elsewhere', now())
            """
        );
        var rest = new Payment("cash", 200_000);
        await WebCounter.RefusedAsync("CREDIT_LIMIT", () => counter.PayAsync(rest));

        await database.RunAsync($"UPDATE customer SET credit_limit = 900000 WHERE id = '{customer}'");
        Assert.NotNull(await counter.PayAsync(rest));
    }

    [Fact]
    public async Task Charging_a_wallet_needs_the_permission_held_now()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        await database.RevokeAsync("payment.momo");
        await WebCounter.RefusedAsync("FORBIDDEN", () =>
            counter.PayAsync(new Payment("momo", 689_000, Phone: "0241234567", Network: "mtn"))
        );
    }

    [Fact]
    public async Task Items_can_be_added_after_a_part_payment_but_not_taken_below_it()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("card", 600_000, "004512"));
        await counter.ScanAsync(WebCounter.Tomatoes);
        var (basket, _) = await counter.ReadAsync();

        await WebCounter.RefusedAsync("TENDER_ACTIVE", () =>
            counter.Checkout.RemoveAsync(counter.Cashier, basket.Lines[0].Id, default)
        );
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 435_000)));
        // 103.508 less 60.00 by card is 43.508, which cash rounds to 43.50.
        Assert.Equal("1035000|-80|0", await database.OneAsync("SELECT concat_ws('|', total, cash_rounding, change) FROM sale"));
    }

    [Fact]
    public async Task A_held_sale_waits_while_the_next_customer_is_served()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo, WebCounter.Tomatoes);
        var (first, _) = await counter.ReadAsync();
        await counter.People.HoldAsync(counter.Cashier, "  Red cap ", default);
        await WebCounter.RefusedAsync("DRAFT_EMPTY", () => counter.People.HoldAsync(counter.Cashier, null, default));
        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("DRAFT_BUSY", () => counter.People.RecallAsync(counter.Cashier, first.Id, default));
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 700_000)));

        await using (var db = await database.Source.OpenConnectionAsync())
        {
            var held = Assert.Single(await BrowserCounter.HeldAsync(db, counter.Cashier, default));
            Assert.Equal(("Red cap", 2, 0), (held.Name, held.Items, held.Paid));
        }
        await counter.People.RecallAsync(counter.Cashier, first.Id, default);
        await counter.People.RecallAsync(counter.Cashier, first.Id, default);

        var (back, _) = await counter.ReadAsync();
        Assert.Equal((first.Id, 2), (back.Id, back.Lines.Count));
        Assert.Equal(first.Id, await counter.PayAsync(new Payment("cash", 1_100_000)));
    }

    /// <summary>Weighed goods cost 34.608. The payer is asked for 34.61 and the sale keeps 34.608.</summary>
    [Fact]
    public async Task A_momo_payment_finishes_the_sale_only_after_the_payer_approves()
    {
        await using var database = await Database.EmptyAsync();
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        paystack.Say("/transaction/verify/", "ongoing");
        await using var worker = await MomoWorker.StartAsync(database, paystack, [.. Enumerable.Repeat(0.3, 60)]);
        var counter = await WebCounter.OpenAsync(database, worker);
        await counter.ScanAsync(WebCounter.Tomatoes);

        Assert.Null(await counter.PayAsync(new Payment("momo", 346_100, Phone: "024 123 4567", Network: "mtn")));
        await WebCounter.RefusedAsync("PAYMENT_UNCONFIRMED", () => counter.PayAsync());
        await WebCounter.RefusedAsync("TENDER_OVERPAID", () => counter.PayAsync(new Payment("cash", 350_000)));
        paystack.Say("/transaction/verify/", "success");
        await Until.TrueAsync(async () => !(await counter.OpenBasketAsync()).Waiting);

        var tender = Assert.Single((await counter.ReadAsync()).Basket.Tenders);
        await WebCounter.RefusedAsync("TENDER_ACTIVE", () => counter.Charges.RemoveAsync(counter.Cashier, tender.Id, default));
        await WebCounter.RefusedAsync("TENDER_ACTIVE", () => counter.People.HoldAsync(counter.Cashier, null, default));
        Assert.NotNull(await counter.PayAsync());

        Assert.Equal("346080|346080|0", await database.OneAsync("SELECT concat_ws('|', total, paid, change) FROM sale"));
        Assert.Equal("346100", await database.OneAsync("SELECT amount FROM payment"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale_tender WHERE payment_id IS NOT NULL"));
    }

    /// <summary>The cashier gave up waiting, and then the customer approved it after all: the money is not lost.</summary>
    [Fact]
    public async Task A_momo_payment_that_arrives_late_can_still_pay_for_a_sale()
    {
        await using var database = await Database.EmptyAsync();
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        paystack.Say("/transaction/verify/", "ongoing");
        await using var worker = await MomoWorker.StartAsync(database, paystack, [.. Enumerable.Repeat(0.3, 60)]);
        var counter = await WebCounter.OpenAsync(database, worker);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("momo", 689_000, Phone: "0241234567", Network: "mtn"));
        var (basket, _) = await counter.ReadAsync();
        await counter.Charges.RemoveAsync(counter.Cashier, basket.Tenders[0].Id, default);
        paystack.Say("/transaction/verify/", "success");
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == MomoStatus.Confirmed);

        var late = new Payment("momo", 0, Reference: basket.Tenders[0].Reference);
        Assert.NotNull(await counter.PayAsync(late));

        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("NOT_FOUND", () => counter.PayAsync(late));
    }
}
