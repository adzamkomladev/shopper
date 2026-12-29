using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Fiscal;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>T08: v1's recorded VAT sales and credit notes, sent in order to a stand-in for the revenue authority's SDC.</summary>
public sealed class FiscalLaneTests : RefundShop
{
    private const string Statuses = "SELECT status FROM fiscal_doc ORDER BY seq";
    private static readonly CommandContext Context = new(Accounts.Register.OrgId, "test");
    private readonly FakeSdc _sdc = new();

    [Fact]
    public async Task Racing_dispatchers_send_every_document_once_and_in_order()
    {
        foreach (var refund in Accounts.Refunds.Select(RefundEvents.Decode))
            await AcceptAsync(refund);
        var recorded = await InvoicesAsync();
        Assert.Equal(12, recorded.Count);
        Assert.Equal(12, Shop.Outbox.Jobs.OfType<FiscalQueued>().Count());

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(DrainAsync)));

        Assert.Equal(recorded, _sdc.Arrivals.Select(a => a.Invoice));
        Assert.Equal(1, _sdc.MostAtOnce);
        Assert.Equal(["accepted"], (await Database.RowsAsync(Statuses)).Distinct());
        // Each document holds the signature given to its own number, and the store's tills hear of it once.
        Assert.Equal(recorded, await Database.RowsAsync("SELECT invoice_number FROM fiscal_doc ORDER BY sdc_counter"));
        Assert.Equal("12", await Database.OneAsync("SELECT count(*) FROM store_change WHERE entity = 'fiscal-doc'"));
        Assert.Equal("12", await AuditsAsync("fiscal.submit"));
        Assert.Equal("12", await AuditsAsync("fiscal.settle"));
        var stored = await Database.RowsAsync("SELECT payload FROM fiscal_doc ORDER BY seq");
        Assert.All(_sdc.Arrivals.Zip(stored), pair =>
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(pair.First.Payload), JsonNode.Parse(pair.Second)))
        );
    }

    /// <summary>Signed or not, nobody knows. The same number is asked about again before any later one is sent.</summary>
    [Theory]
    [InlineData("lost")]
    [InlineData("503")]
    [InlineData("401")]
    [InlineData("200")]
    public async Task An_unknown_answer_is_resolved_before_the_next_document(string fault)
    {
        var recorded = await InvoicesAsync();
        _sdc.Fault = _ => fault;
        Assert.Equal(new FiscalTurn(FiscalTurn.Waiting, 1), await Lane().SubmitNextAsync(Context, Store, default));
        Assert.Equal(new FiscalTurn(FiscalTurn.Waiting, 2), await Lane().SubmitNextAsync(Context, Store, default));
        Assert.Equal(["submitted", "pending"], (await Database.RowsAsync(Statuses)).Distinct());
        Assert.NotEqual("null", await Database.OneAsync("SELECT last_error FROM fiscal_doc WHERE status = 'submitted'"));

        _sdc.Fault = _ => null;
        await DrainAsync();

        Assert.Equal([recorded[0], recorded[0], .. recorded], _sdc.Arrivals.Select(a => a.Invoice));
        Assert.Equal(recorded, _sdc.Signed);
        Assert.Equal(["accepted"], (await Database.RowsAsync(Statuses)).Distinct());
        Assert.Equal(["null"], (await Database.RowsAsync("SELECT last_error FROM fiscal_doc")).Distinct());
    }

    [Fact]
    public async Task A_process_that_stops_mid_call_leaves_its_document_first_in_line()
    {
        var recorded = await InvoicesAsync();
        using var stop = new CancellationTokenSource();
        var gate = new TaskCompletionSource();
        _sdc.Gate = gate.Task;
        var sending = Lane().SubmitNextAsync(Context, Store, stop.Token);
        await Until.TrueAsync(() => Task.FromResult(_sdc.Signed.Count == 1));
        // Another process, while the first is still waiting to hear.
        Assert.Equal(FiscalTurn.Busy, (await Lane().SubmitNextAsync(Context, Store, default)).State);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        gate.SetResult();

        await DrainAsync();

        Assert.Equal([recorded[0], .. recorded], _sdc.Arrivals.Select(a => a.Invoice));
        Assert.Equal(recorded, _sdc.Signed);
        Assert.Equal("5", await AuditsAsync("fiscal.settle"));
    }

    [Fact]
    public async Task A_rejection_is_final_and_lets_the_next_document_through()
    {
        var recorded = await InvoicesAsync();
        _sdc.Fault = invoice => invoice == recorded[1] ? "422" : null;
        await DrainAsync();
        await DrainAsync();

        Assert.Equal(recorded, _sdc.Arrivals.Select(a => a.Invoice));
        Assert.Equal(["accepted", "rejected", "accepted", "accepted", "accepted"], await Database.RowsAsync(Statuses));
        Assert.Equal("E_TIN", await Database.OneAsync("SELECT rejection_code FROM fiscal_doc WHERE status = 'rejected'"));
    }

    [Fact]
    public async Task A_document_v1_gave_up_on_can_be_sent_again()
    {
        var id = Guid.Parse((await Database.RowsAsync("SELECT id FROM fiscal_doc ORDER BY seq"))[0]);
        Assert.Equal("CONFLICT", (await Assert.ThrowsAsync<RuleException>(() => Lane().RetryAsync(Context, id, default))).Code);
        await Database.RunAsync($"UPDATE fiscal_doc SET status = 'dead', attempts = 10 WHERE id = '{id}'");
        await DrainAsync();
        Assert.Equal(4, _sdc.Signed.Count);
        var staged = Shop.Outbox.Jobs.Count;

        await Lane().RetryAsync(Context, id, default);

        Assert.Equal([new FiscalQueued(Accounts.Register.OrgId, Store)], Shop.Outbox.Jobs.Skip(staged));
        await DrainAsync();
        Assert.Equal(5, _sdc.Signed.Count);
        Assert.Equal("1", await AuditsAsync("fiscal.retry"));
    }

    [Fact]
    public async Task Without_an_SDC_the_documents_wait_and_configuring_one_resumes_them()
    {
        var off = new FiscalLane(Shop.Commands, Database.Source, new Sdc(new SdcSettings(null, null)));
        var audits = await Database.OneAsync("SELECT count(*) FROM audit_log");
        var staged = Shop.Outbox.Jobs.Count;
        Assert.Equal(FiscalTurn.Idle, (await off.SubmitNextAsync(Context, Store, default)).State);
        await off.ResumeAsync("test", default);
        Assert.Equal(staged, Shop.Outbox.Jobs.Count);
        Assert.Equal(audits, await Database.OneAsync("SELECT count(*) FROM audit_log"));
        Assert.Equal(["pending"], (await Database.RowsAsync(Statuses)).Distinct());

        await Lane().ResumeAsync("test", default);
        Assert.Equal([new FiscalQueued(Accounts.Register.OrgId, Store)], Shop.Outbox.Jobs.Skip(staged));
    }

    [Fact]
    public async Task An_old_register_server_still_records_an_invoice_when_rolling_back()
    {
        await Database.RunAsync(
            """
            WITH old AS (DELETE FROM fiscal_doc WHERE seq = 2 RETURNING *)
            INSERT INTO fiscal_doc (id,org_id,store_id,branch_id,kind,sale_id,invoice_number,payload)
            SELECT id,org_id,store_id,branch_id,kind,sale_id,invoice_number,payload FROM old
            """
        );
        Assert.Equal(["1", "3", "4", "5", "6"], await Database.RowsAsync("SELECT seq FROM fiscal_doc ORDER BY seq"));
        await DrainAsync();
        Assert.Equal(5, _sdc.Signed.Count);
    }

    [Fact]
    public async Task The_database_itself_refuses_a_second_document_in_flight()
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            Database.RunAsync("UPDATE fiscal_doc SET status = 'submitted'")
        );
        Assert.Equal("fiscal_doc_active", refused.ConstraintName);
    }

    public override async ValueTask DisposeAsync()
    {
        _sdc.Dispose();
        await base.DisposeAsync();
    }

    private static Guid Store => Accounts.Register.StoreId;

    /// <summary>Its own every time, as a restarted process has.</summary>
    private FiscalLane Lane() => new(Shop.Commands, Database.Source, new Sdc(_sdc.Settings));

    private async Task DrainAsync()
    {
        while ((await Lane().SubmitNextAsync(Context, Store, default)).State is var state && state != FiscalTurn.Idle)
            if (state == FiscalTurn.Busy)
                await Task.Delay(5);
    }

    private Task<List<string>> InvoicesAsync() =>
        Database.RowsAsync("SELECT invoice_number FROM fiscal_doc ORDER BY created_at, id");

    private Task<string> AuditsAsync(string command) =>
        Database.OneAsync($"SELECT count(*) FROM audit_log WHERE command = '{command}'");
}
