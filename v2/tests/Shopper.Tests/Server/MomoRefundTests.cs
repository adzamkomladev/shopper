using Shopper.Application.Payments;
using Shopper.Domain.Refunds;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>v1's one MoMo refund, sent back through the real workflow to a Paystack that answers over HTTP.</summary>
public sealed class MomoRefundTests : IAsyncLifetime
{
    private readonly FakePaystack _paystack = new();
    private Database _database = null!;
    private Guid _id;

    public async ValueTask InitializeAsync()
    {
        _database = await Database.CreateAsync(Accounts.Dump);
        var shop = new Shop(_database);
        await _database.RunAsync(
            $"INSERT INTO receipt_block (org_id, device_id, start, \"end\") VALUES ('{Accounts.Register.OrgId}', '{Accounts.Register.DeviceId}', 101, 200)"
        );
        foreach (var sale in Accounts.Sales)
            await shop.AcceptAsync(sale, Accounts.Register, Accounts.Proof);
        var refunds = new Application.Refunds.RefundAcceptance(shop.Commands);
        foreach (var refund in Accounts.Refunds.Select(RefundEvents.Decode).Where(r => r.Refund.Tender.Kind != "cash"))
            await refunds.AcceptAsync(Accounts.Register, refund, Accounts.Proof, default);
        _id = shop.Outbox.Jobs.OfType<MomoRefundMoved>().Single().Id;
    }

    public async ValueTask DisposeAsync()
    {
        _paystack.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task A_refund_is_asked_for_once_and_settled_by_the_event()
    {
        _paystack.Say("/refund", "pending");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        await worker.StageAsync(new MomoRefundMoved(Accounts.Register.OrgId, _id));
        await worker.StageAsync(new MomoRefundMoved(Accounts.Register.OrgId, _id));
        await Until.TrueAsync(async () => (await ReadAsync(worker)).ProviderReference == "77");

        var reference = (await ReadAsync(worker)).Reference;
        var sent = new ProviderEvent("refund.processed", reference, 40_000, null, "77");
        Assert.False(await worker.Refunds.ApplyAsync(sent with { RefundId = "78" }, "test", default));
        Assert.False(await worker.Refunds.ApplyAsync(sent with { Amount = 10 }, "test", default));
        Assert.True(await worker.Refunds.ApplyAsync(sent, "test", default));

        Assert.Equal("processed", (await ReadAsync(worker)).Status);
        await Until.TrueAsync(async () =>
            await _database.OneAsync($"SELECT status FROM workflow_run WHERE instance_id = '{_id}'") == "completed"
        );
        var asked = Assert.Single(_paystack.Asked);
        Assert.Equal((400, reference), ((int)asked.Body!["amount"]!, (string)asked.Body["transaction"]!));
    }

    /// <summary>Paystack repeats events. The first refund's must not settle a second one of the same size.</summary>
    [Fact]
    public async Task A_repeated_event_never_settles_another_refund()
    {
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var reference = (await ReadAsync(worker)).Reference;
        var sent = new ProviderEvent("refund.processed", reference, 40_000, RefundReference: "R1");
        Assert.True(await worker.Refunds.ApplyAsync(sent, "test", default));
        await _database.RunAsync(
            $"""
            INSERT INTO payment_refund (id, org_id, payment_id, refund_id, amount, status)
            SELECT '{Guid.CreateVersion7()}', p.org_id, p.payment_id, r.id, p.amount, 'pending' FROM payment_refund p
            JOIN refund r ON r.tender_kind = 'card' WHERE p.id = '{_id}'
            """
        );

        await worker.Refunds.ApplyAsync(sent, "test", default);

        // Nor does an event about it that says neither the provider's id nor anything heard before.
        Assert.False(await worker.Refunds.ApplyAsync(sent with { RefundReference = "R2" }, "test", default));
        Assert.Equal("1", await _database.OneAsync("SELECT count(*) FROM payment_refund WHERE status = 'pending'"));
    }

    /// <summary>The event comes while the provider's older answer is on its way back.</summary>
    [Fact]
    public async Task A_refund_settled_before_its_own_answer_leaves_no_workflow_waiting()
    {
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var sent = new ProviderEvent("refund.processed", (await ReadAsync(worker)).Reference, 40_000, null, "77");
        _paystack.Answers["/refund"] = () =>
        {
            worker.Refunds.ApplyAsync(sent, "test", default).GetAwaiter().GetResult();
            return (200, """{"status":true,"data":{"id":77,"status":"pending"}}""");
        };
        await worker.StageAsync(new MomoRefundMoved(Accounts.Register.OrgId, _id));
        await Until.TrueAsync(async () =>
            await _database.OneAsync(
                $"SELECT coalesce((SELECT status || current_step FROM workflow_run WHERE instance_id = '{_id}'), '')"
            ) == "completedsettled"
        );
        Assert.Equal("processed", (await ReadAsync(worker)).Status);
    }

    /// <summary>The money may have moved, so nothing asks again; a person is told to look.</summary>
    [Fact]
    public async Task A_refund_whose_answer_was_lost_is_never_sent_twice()
    {
        _paystack.Answers["/refund"] = () => (502, "bad gateway");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        await worker.StageAsync(new MomoRefundMoved(Accounts.Register.OrgId, _id));
        await Until.TrueAsync(async () => (await ReadAsync(worker)).Reason is not null);

        await Task.Delay(1_500);
        Assert.StartsWith("The refund request did not complete", (await ReadAsync(worker)).Reason);
        Assert.Single(_paystack.Asked);
        // A process that died after asking left its claim. The next one must not ask.
        var context = new CommandContext(Accounts.Register.OrgId, "test");
        var at = new Checkpoint(_id.ToString(), "momo-refund", "ask", "waiting");
        Assert.False(await worker.Refunds.ClaimAsync(context, at, await ReadAsync(worker), default));
    }

    [Fact]
    public async Task A_refund_nobody_reported_on_is_asked_about()
    {
        _paystack.Say("/refund", "pending");
        _paystack.Say("/refund/77", "processed");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        await worker.StageAsync(new MomoRefundMoved(Accounts.Register.OrgId, _id));

        await Until.TrueAsync(async () => (await ReadAsync(worker)).Status == "processed");
    }

    private Task<MomoRefund> ReadAsync(MomoWorker worker) => worker.Refunds.ReadAsync(Accounts.Register.OrgId, _id, default);
}
