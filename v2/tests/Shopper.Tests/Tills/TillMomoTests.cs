using System.Net;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Mobile money on a native till, through the running box and a stand-in for Paystack.</summary>
public sealed class TillMomoTests
{
    private const string Milo = "6034000120024";
    private const string Tomatoes = "2000001012369";

    [Fact]
    public async Task An_approval_finishes_a_weighed_sale_even_after_the_till_was_closed()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, paystack.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(efua, Tomatoes);

        var asked = await till.Counter.AskMomoAsync(efua, basket, 346_100, "024 123 4567", "mtn");
        var payment = Assert.Single(asked.Payments);
        Assert.True(asked.Waiting);
        Assert.Equal((346_080, "******4567"), (payment.Tender.Amount, payment.Phone));
        // Pressing again asks once; asking somebody else has to wait.
        asked = await till.Counter.AskMomoAsync(efua, asked, 346_100, "0241234567", "mtn");
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM payment"));
        Assert.Equal(
            "DRAFT_BUSY",
            await RefusedAsync(() => till.Counter.AskMomoAsync(efua, asked, 346_100, "0551234567", "mtn"))
        );
        Assert.Equal("PAYMENT_UNCONFIRMED", await RefusedAsync(() => till.Counter.PayAsync(efua, asked, null)));
        Assert.DoesNotContain("0241234567", string.Join('\n', await till.RowsAsync("SELECT payload FROM till_audit")));

        await till.RestartAsync();
        await SucceedAsync(box, payment.Tender.Reference!, 3_461);
        await till.Till.SyncOnceAsync();
        var paid = await till.Counter.ReadAsync(efua);
        Assert.True(paid.Covered);
        Assert.Equal("DRAFT_BUSY", await RefusedAsync(() => till.Counter.RemoveTenderAsync(efua, payment.Tender.Id)));
        var receipt = (await till.Counter.PayAsync(efua, paid, null)).Receipt!;
        Assert.Equal((346_080, "******4567"), (receipt.Total, receipt.Tenders.Single().Phone));
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(payment.Tender.Reference, await database.OneAsync("SELECT payment_id FROM sale_tender WHERE kind = 'momo'"));
        Assert.Empty(await till.Counter.FreeMomoAsync(efua));
    }

    [Fact]
    public async Task Money_that_came_in_late_pays_for_the_next_basket()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, paystack.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var asked = await AskAsync(till, efua, 200_000);
        var late = asked.Payments.Single().Tender;
        // The customer did not answer, so the cashier took cash instead.
        var basket = await till.Counter.RemoveTenderAsync(efua, late.Id);
        Assert.NotNull((await till.Counter.PayAsync(efua, basket, TestTill.Cash(700_000))).Receipt);
        // By then this till had given up on it, so only the server can say that the money came after all.
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE payment_intent SET status = 'expired'"));
        await SucceedAsync(box, late.Reference!, 2_000);
        await till.Till.SyncOnceAsync();

        var free = Assert.Single(await till.Counter.FreeMomoAsync(efua));
        Assert.Equal((200_000, "confirmed"), (free.Amount, free.Status));
        basket = await till.Counter.ScanAsync(efua, Milo);
        var restricted = new Cashier(efua.Session with { Permissions = [Shopper.Domain.Access.Permissions.Sell] });
        Assert.Empty(await till.Counter.FreeMomoAsync(restricted));
        Assert.Equal("FORBIDDEN", await RefusedAsync(() => till.Counter.UseMomoAsync(restricted, basket, free.Reference)));
        basket = await till.Counter.UseMomoAsync(efua, basket, free.Reference);
        Assert.Equal(489_000, basket.Due(TenderKinds.Cash).Balance);
        Assert.Empty(await till.Counter.FreeMomoAsync(efua));
        Assert.NotNull((await till.Counter.PayAsync(efua, basket, TestTill.Cash(489_000))).Receipt);
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    /// <summary>The basket they paid for was emptied, and the till was off until long after.</summary>
    [Fact]
    public async Task Money_for_an_emptied_basket_is_found_days_later()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, paystack.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var reference = (await AskAsync(till, efua, 200_000)).Payments.Single().Tender.Reference!;
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                UPDATE payment_intent SET status = 'expired', created_at = '2026-01-01T00:00:00.000Z';
                UPDATE sale_draft_tender SET status = 'expired';
                """
            )
        );
        await till.Counter.EmptyAsync(efua);
        await SucceedAsync(box, reference, 2_000);
        await till.Till.SyncOnceAsync();
        Assert.Equal(reference, Assert.Single(await till.Counter.FreeMomoAsync(efua)).Reference);
    }

    [Fact]
    public async Task A_return_sends_back_by_MoMo_no_more_than_MoMo_paid()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, paystack.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var asked = await AskAsync(till, efua, 200_000);
        await SucceedAsync(box, asked.Payments.Single().Tender.Reference!, 2_000);
        await till.Till.SyncOnceAsync();
        var paid = await till.Counter.ReadAsync(efua);
        var receipt = (await till.Counter.PayAsync(efua, paid, TestTill.Cash(489_000))).Receipt!;
        await box.KillAsync();

        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        var order = new ReturnOrder(Guid.CreateVersion7(), [all], TenderKinds.Momo, "Dented");
        Assert.Equal("REFUND_EXCEEDS_TENDER", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, order)));
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM refund"));
    }

    [Fact]
    public async Task A_request_nobody_heard_leaves_the_basket_free_to_pay_another_way()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        // This shop has no mobile money: refused outright, and nothing is left waiting.
        Assert.Equal("MOMO_OFF", await RefusedAsync(() => AskAsync(till, efua, 200_000)));
        var basket = await till.Counter.ReadAsync(efua);
        Assert.Empty(basket.Payments);
        await box.KillAsync();
        // The line is dead: it may or may not have been heard, so it stays until the server can say.
        Assert.Equal(
            "PAYMENT_UNCONFIRMED",
            await RefusedAsync(() => till.Counter.AskMomoAsync(efua, basket, 200_000, "0241234567", "mtn"))
        );
        basket = await till.Counter.ReadAsync(efua);
        Assert.True(basket.Waiting);
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.True((await till.Counter.ReadAsync(efua)).Waiting);
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(db, "UPDATE payment_intent SET created_at = '2026-01-01T00:00:00.000Z'")
        );
        await till.Till.SyncOnceAsync();
        basket = await till.Counter.ReadAsync(efua);
        Assert.False(basket.Waiting);
        Assert.Equal("failed", basket.Payments.Single().Status);
        Assert.NotNull((await till.Counter.PayAsync(efua, basket, TestTill.Cash(700_000))).Receipt);
    }

    private static async Task<BasketView> AskAsync(TestTill till, Cashier cashier, long amount)
    {
        var basket = await till.Counter.ScanAsync(cashier, Milo);
        return await till.Counter.AskMomoAsync(cashier, basket, amount, "0241234567", "mtn");
    }

    /// <summary>Paystack's signed word that the payer approved.</summary>
    private static async Task SucceedAsync(Box box, string reference, long pesewas)
    {
        var data = $$"""{"reference":"{{reference}}","status":"success","amount":{{pesewas}},"currency":"GHS"}""";
        var sent = FakePaystack.Event("charge.success", data);
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(sent.Body),
        };
        message.Headers.Add(sent.Header, sent.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(message)).StatusCode);
    }

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
