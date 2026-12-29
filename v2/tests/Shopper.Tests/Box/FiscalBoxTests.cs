using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T08: a till's VAT sale and credit note, through the real box to a stand-in SDC, across a power cut.</summary>
public sealed class FiscalBoxTests
{
    private const string Invoices = "SELECT invoice_number FROM fiscal_doc ORDER BY seq";
    private const string Accepted = "SELECT count(*) FROM fiscal_doc WHERE status = 'accepted'";

    [Fact]
    public async Task Power_loss_after_the_SDC_signed_leaves_one_signature_each_in_receipt_order()
    {
        using var sdc = new FakeSdc();
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        // The shop trades before it has an SDC: its first document waits.
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var sold = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!;
        await till.Till.SyncOnceAsync();
        Assert.Equal("pending", await database.OneAsync("SELECT status FROM fiscal_doc"));
        await box.KillAsync();

        var gate = new TaskCompletionSource();
        sdc.Gate = gate.Task;
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(() => Task.FromResult(sdc.Signed.Count == 1), () => box.Log);
        // A sale is never held up by the SDC, and its credit note queues behind it.
        await till.Till.SyncOnceAsync();
        var found = await till.Till.Returns.OpenAsync(sold.SaleId);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1000);
        await till.Till.Returns.RefundAsync(cashier, found, new(Guid.CreateVersion7(), [all], TenderKinds.Cash, "Dented"));
        await till.SellAsync(cashier, WebCounter.Milo, 700_000);
        await till.Till.SyncOnceAsync();
        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM fiscal_doc") == "3", () => box.Log);
        Assert.Single(sdc.Arrivals);
        await box.KillAsync();
        Assert.Equal(["submitted", "pending", "pending"], await database.RowsAsync("SELECT status FROM fiscal_doc ORDER BY seq"));
        gate.SetResult();

        await box.StartAsync();
        await Until.TrueAsync(async () => await database.OneAsync(Accepted) == "3", () => box.Log, 80);

        var recorded = await database.RowsAsync(Invoices);
        Assert.Equal(recorded, sdc.Signed);
        Assert.Equal([recorded[0], .. recorded], sdc.Arrivals.Select(a => a.Invoice));
        Assert.Equal(1, sdc.MostAtOnce);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE kind = 'credit_note'"));
        Assert.Equal("3", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'fiscal.settle'"));
        var refund = await database.OneAsync("SELECT id FROM refund");
        var path = $"/refunds/{refund}/receipt.pdf";
        using var owner = new Browser(box.Address);
        Assert.NotEqual(System.Net.HttpStatusCode.OK, await owner.StatusAsync(path));
        await owner.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        var creditNote = await owner.ReadAsync(path);
        Assert.Contains("CREDIT NOTE", creditNote);
        Assert.Contains("SIG2", creditNote);
        Assert.Contains("/ASCIIHexDecode", creditNote);
        Assert.Equal(creditNote, await owner.ReadAsync(path));
        Assert.Contains("SDC-TEST-01", await owner.ReadAsync($"/refunds/{refund}"));
        // The lane now sleeps; the next sale wakes it, and the till takes the signatures it is told about.
        await till.SellAsync(cashier, WebCounter.Milo, 700_000);
        await till.Till.SyncOnceAsync();
        await Until.TrueAsync(async () => await database.OneAsync(Accepted) == "4", () => box.Log);
        await till.Till.SyncOnceAsync();
        Assert.Equal("4", await till.OneAsync("SELECT CAST(count(*) AS TEXT) FROM reference WHERE entity = 'fiscal-doc'"));
        Assert.Equal("3", await till.OneAsync("SELECT count(*) FROM receipt_output WHERE instr(pdf, 'SDC-TEST-01')>0"));
        Assert.Equal(
            "1",
            await till.OneAsync("SELECT count(*) FROM refund WHERE json_extract(receipt, '$.fiscal.sdcId')='SDC-TEST-01'")
        );
    }
}
