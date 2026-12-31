using System.Net;
using System.Text.Json.Nodes;
using Shopper.Desktop.Storage;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>A till that catches up without the feed still learns which of its papers the SDC signed.</summary>
public sealed class SnapshotMarkTests
{
    private const string SignedSales = "SELECT count(*) FROM local_sale WHERE json_extract(receipt,'$.fiscal.signature')='SIG1'";
    private const string SignedRefunds = "SELECT count(*) FROM refund WHERE json_extract(receipt,'$.fiscal.signature')='SIG2'";
    private const string SignedPdfs = "SELECT count(*) FROM receipt_output WHERE instr(pdf,'SDC-TEST-01')>0";
    private const string Cursor = "SELECT pull_cursor FROM till_state";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_snapshot_brings_the_marks_it_skipped_even_after_an_interruption_and_past_one_page(bool legacy)
    {
        using var sdc = new FakeSdc();
        await using var db = await Database.EmptyAsync();
        var (shop, stranger) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var (sale, refund) = await SellAndReturnAsync(till);
        if (legacy)
            await till.Till.Store.WriteAsync(local =>
                local.Execute($"UPDATE local_sale SET receipt=json_remove(receipt,'$.header.vatInvoice') WHERE id={sale}")
            );
        // More provisional papers than one request may name, all ahead of the real one.
        await till.Till.Store.WriteAsync(local =>
            local.Execute(
                $"""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<501)
                INSERT INTO local_sale (id,org_id,device_id,local_id,payload,content_hash,receipt)
                SELECT printf('00000000-0000-7000-8000-%012x',i),org_id,device_id,printf('00000000-0000-7000-8000-%012x',i),
                  payload,content_hash,receipt FROM local_sale,n WHERE id={sale}
                """
            )
        );
        await SignAsync(box, db, sdc);
        await till.Till.Store.WriteAsync(local => local.Execute($"UPDATE till_state SET pull_cursor='999999'"));

        await db.RunAsync("ALTER TABLE fiscal_doc RENAME TO fiscal_doc_away");
        await Assert.ThrowsAsync<ServerUnreachable>(() => till.Till.SyncOnceAsync());
        Assert.Equal("999999", await till.OneAsync(Cursor));
        await db.RunAsync("ALTER TABLE fiscal_doc_away RENAME TO fiscal_doc");
        await till.Till.SyncOnceAsync();

        Assert.NotEqual("999999", await till.OneAsync(Cursor));
        Assert.Equal("1", await till.OneAsync(SignedSales));
        Assert.Equal("1", await till.OneAsync(SignedRefunds));
        Assert.Equal("1", await till.OneAsync(SignedPdfs));

        // Another register of the same branch learns nothing about them, and nobody may ask without end.
        Assert.Equal((HttpStatusCode.OK, 0), await AskAsync(box, stranger, [sale], [refund]));
        // The till that issued them does, but a sale's id is not a refund's.
        Assert.Equal(2, (await till.Till.Client.SignaturesAsync(new([sale], [refund]))).Signatures.Count);
        Assert.Empty((await till.Till.Client.SignaturesAsync(new([refund], [sale]))).Signatures);
        var many = Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(box, stranger, many, [])).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(box, stranger, [], many)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(box, null, [sale], [])).Status);
    }

    [Fact]
    public async Task Marks_an_earlier_build_only_stored_are_applied_by_the_upgrade()
    {
        using var sdc = new FakeSdc();
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await SellAndReturnAsync(till);
        var before = await till.RowsAsync("SELECT receipt FROM local_sale UNION ALL SELECT receipt FROM refund");
        await SignAsync(box, db, sdc);
        await till.Till.SyncOnceAsync();
        // As the earlier build left it: the feed's rows are here and the papers are still provisional.
        await till.Till.Store.WriteAsync(local =>
        {
            local.Execute($"UPDATE local_sale SET receipt={before[0]}");
            local.Execute($"UPDATE refund SET receipt={before[1]}");
            return local.Execute($"UPDATE receipt_output SET pdf=CAST('old' AS BLOB),next_upload_at=9999999999999");
        });
        Assert.Equal("0", await till.OneAsync(SignedSales));

        await using var step = typeof(LocalStore).Assembly.GetManifestResourceStream("0020");
        Assert.NotNull(step);
        using var reader = new StreamReader(step);
        var sql = await reader.ReadToEndAsync();
        await till.Till.Store.WriteAsync(local =>
        {
            using var command = local.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

        Assert.Equal("1", await till.OneAsync(SignedSales));
        Assert.Equal("1", await till.OneAsync(SignedRefunds));
        // The paper is drawn again by the next pass, whether or not there is somewhere to send it.
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await till.OneAsync(SignedPdfs));
    }

    private static async Task<(Guid Sale, Guid Refund)> SellAndReturnAsync(TestTill till)
    {
        var cashier = await till.ReadyAsync();
        var sale = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!.SaleId;
        await till.Till.SyncOnceAsync();
        var found = await till.Till.Returns.OpenAsync(sale);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1000);
        var refund = Guid.CreateVersion7();
        await till.Till.Returns.RefundAsync(cashier, found, new(refund, [all], TenderKinds.Cash, "Dented"));
        await till.Till.SyncOnceAsync();
        return (sale, refund);
    }

    private static async Task SignAsync(Box box, Database db, FakeSdc sdc)
    {
        await box.KillAsync();
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM fiscal_doc WHERE status='accepted'") == "2",
            () => box.Log
        );
    }

    private static async Task<(HttpStatusCode Status, int Marks)> AskAsync(
        Box box,
        DemoRegister? register,
        Guid[] sales,
        Guid[] refunds
    )
    {
        static JsonArray Ids(Guid[] ids) => new([.. ids.Select(id => (JsonNode)id.ToString())]);
        var body = new JsonObject { ["saleIds"] = Ids(sales), ["refundIds"] = Ids(refunds) }.ToJsonString();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/snapshot/signatures")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        var headers = new Dictionary<string, string>();
        register?.Authorize(headers);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        using var answer = await box.Http.SendAsync(request);
        var said = JsonNode.Parse(await answer.Content.ReadAsStringAsync());
        return (answer.StatusCode, said?["signatures"]?.AsArray().Count ?? 0);
    }
}
