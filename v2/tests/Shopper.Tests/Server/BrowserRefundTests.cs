using Shopper.Application.Access;
using Shopper.Application.Checkout;
using Shopper.Contracts;
using Shopper.Domain.Refunds;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Taking goods back at a browser register, and when a manager has to be there.</summary>
public sealed class BrowserRefundTests
{
    [Fact]
    public async Task The_cashier_cannot_return_half_a_tin()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var order = await SellAsync(database, counter, 500);
        await WebCounter.RefusedAsync("QUANTITY_INVALID", () => counter.Refunds.RefundAsync(counter.Cashier, order, default));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM refund"));
    }

    private const string Kept = "SELECT concat_ws('|', count(*), sum(total)) FROM refund";

    [Fact]
    public async Task One_of_two_comes_back_and_pressing_twice_refunds_once()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var order = await SellAsync(database, counter, 1_000);

        await counter.Refunds.RefundAsync(counter.Cashier, order, default);
        await counter.Refunds.RefundAsync(counter.Cashier, order, default);

        // 68.90 back; half of what was sold.
        Assert.Equal("1|689000", await database.OneAsync(Kept));
        Assert.Equal("BR01-T01-000002", await database.OneAsync("SELECT credit_note_number FROM refund"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        await WebCounter.RefusedAsync("REFUND_EXCEEDS_SALE", () =>
            counter.Refunds.RefundAsync(counter.Cashier, Whole(order), default)
        );
        Assert.Equal("1|689000", await database.OneAsync(Kept));
        // The refused one gave its number back.
        Assert.Equal("2", await database.OneAsync("SELECT max(receipt_used) FROM device"));
    }

    [Fact]
    public async Task After_thirty_days_a_manager_types_their_pin()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var order = await SellAsync(database, counter, 2_000);
        // A sale cannot be edited, not even by the shop's own code, so the test lifts the guard to age one.
        await database.RunAsync(
            "ALTER TABLE sale DISABLE TRIGGER USER; UPDATE sale SET occurred_at = now() - interval '31 days'; ALTER TABLE sale ENABLE TRIGGER USER"
        );
        List<Manager> managers;
        await using (var db = await database.Source.OpenConnectionAsync())
            managers = await BrowserRefunds.ManagersAsync(db, counter.Cashier, default);
        var yaw = managers.Single(m => m.Name == "Yaw Boateng").Id;
        Assert.DoesNotContain(managers, m => m.Id == counter.Cashier.UserId);
        Task Try(RefundOrder with) => counter.Refunds.RefundAsync(counter.Cashier, with, default);

        await WebCounter.RefusedAsync("APPROVAL_REQUIRED", () => Try(order));
        await WebCounter.RefusedAsync("APPROVAL_REFUSED", () => Try(order with { ManagerId = yaw, Pin = "0000" }));
        // A cashier's own PIN is right, but it approves nothing.
        await WebCounter.RefusedAsync("INVALID_SESSION", () =>
            Try(order with { ManagerId = counter.Cashier.UserId, Pin = "1234" })
        );
        Assert.Equal("1", await database.OneAsync($"SELECT attempts FROM cashier_pin WHERE user_id = '{yaw}'"));
        await Try(order with { ManagerId = yaw, Pin = "1357" });

        Assert.Equal("1|1378000", await database.OneAsync(Kept));
        Assert.Equal(
            yaw.ToString(),
            await database.OneAsync("SELECT approver_id FROM audit_log WHERE command = 'refund.accept'")
        );
    }

    [Fact]
    public async Task A_remote_answer_survives_a_lost_reply_but_not_a_changed_return_or_a_second_use()
    {
        await using var database = await Database.EmptyAsync();
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(database, provider);
        var counter = await WebCounter.OpenAsync(database, worker);
        var original = await SellAsync(database, counter, 1_000);
        var approvals = new ApprovalRequests(worker.Commands);
        var body = $$$"""
            {"kind":"refund","amount":689000,"reason":"Damaged","saleId":"{{{original.SaleId}}}",
             "goods":{"method":"cash","lines":[{"id":"{{{original.Lines[
                0
            ].LineId}}}","name":"Milo tin 400 g","unit":"each","quantity":1000}]}}
            """;
        var ask = System.Text.Json.JsonSerializer.Deserialize(body, ContractsJson.Default.ApprovalAsk)!;
        var request = await approvals.RequestAsync(counter.Cashier.Context("test"), ask, default);
        var order = original with { ApprovalId = request.Id };
        Task Try(RefundOrder typed) => counter.Refunds.RefundAsync(counter.Cashier, typed, default);
        await WebCounter.RefusedAsync("APPROVAL", () => Try(order));
        var manager = new CommandContext(counter.Cashier.OrgId, "test")
        {
            ActorId = Guid.Parse(await database.OneAsync("""SELECT id FROM "user" WHERE name='Yaw Boateng'""")),
        };
        await approvals.DecideAsync(manager, request.Id, new ApprovalAnswer("approved"), default);
        await WebCounter.RefusedAsync("APPROVAL", () => Try(Whole(order)));
        await WebCounter.RefusedAsync("APPROVAL", () => Try(order with { Reason = "Lost" }));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM refund"));
        await WebCounter.RefusedAsync("APPROVAL", () => Try(order with { Method = "card", CardReference = "R-551" }));
        await Try(order);
        await Try(order);
        await WebCounter.RefusedAsync("APPROVAL", () => Try(order with { Id = Guid.CreateVersion7() }));
        Assert.Equal("1|689000", await database.OneAsync(Kept));
        Assert.Equal(manager.ActorId.ToString(), await database.OneAsync("SELECT approver_id FROM refund"));
    }

    [Fact]
    public async Task Money_goes_back_only_where_it_can_be_traced()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database, who: "Yaw Boateng");
        var order = await SellAsync(database, counter, 1_000);
        Task Try(RefundOrder with) => counter.Refunds.RefundAsync(counter.Cashier, with, default);

        await WebCounter.RefusedAsync("TENDER_INVALID", () => Try(order with { Method = "momo" }));
        await WebCounter.RefusedAsync("TENDER_INVALID", () => Try(order with { Method = "card" }));
        await WebCounter.RefusedAsync("TENDER_INVALID", () => Try(order with { Method = "credit" }));
        await Try(order with { Method = "card", CardReference = "R-551" });

        Assert.Equal("card|R-551", await database.OneAsync("SELECT concat_ws('|', tender_kind, tender_reference) FROM refund"));
    }

    [Fact]
    public async Task A_card_refund_without_a_card_sale_closes_without_a_false_difference()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(db, who: "Yaw Boateng");
        var order = await SellAsync(db, counter, 2000);
        await counter.Refunds.RefundAsync(counter.Cashier, order with { Method = "card", CardReference = "R-552" }, default);
        var shift = (await counter.ShiftAsync())!;
        var totals = await counter.TotalsAsync();
        var counted = WebCounter.Counted(totals.Cash.Expected) with { Card = -1_378_000 };
        Assert.Equal(shift.Id, await counter.Closing.CountAsync(counter.Cashier, shift.Id, counted, default));
        Assert.Equal(
            "-1378000|-1378000|0",
            await db.OneAsync("SELECT concat_ws('|', expected, declared, variance) FROM shift_tender WHERE tender='card'")
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    private static async Task<RefundOrder> SellAsync(Database database, WebCounter counter, long back)
    {
        await counter.ScanAsync(WebCounter.Milo, WebCounter.Milo);
        var (basket, _) = await counter.ReadAsync();
        var sale = (await counter.PayAsync(new Payment("cash", 1_400_000)))!.Value;
        var line = Guid.Parse(await database.OneAsync($"SELECT id FROM sale_line WHERE sale_id = '{sale}'"));
        Assert.Single(basket.Lines);
        return new RefundOrder(Guid.CreateVersion7(), sale, [new ReturnedLine(line, back)], "cash", "Damaged");
    }

    private static RefundOrder Whole(RefundOrder order) =>
        order with
        {
            Id = Guid.CreateVersion7(),
            Lines = [new ReturnedLine(order.Lines[0].LineId, 2_000)],
        };
}
