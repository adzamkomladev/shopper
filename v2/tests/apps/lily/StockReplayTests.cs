using System.Text.Json;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class StockReplayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stock_loss_sends_queued_wallet_refunds_to_review_when_the_till_has_no_answer(bool reachedProvider)
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        provider.Say("/refund", "processed");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var basket = await till.Counter.ScanAsync(manager, WebCounter.Milo);
        await till.Counter.AskMomoAsync(manager, basket, 689_000, "0241234567", "mtn");
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
        await till.Till.SyncOnceAsync();
        var paid = await till.Counter.ReadAsync(manager);
        var receipt = (await till.Counter.PayAsync(manager, paid, null)).Receipt!;
        await till.Till.SyncOnceAsync();
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var line = found.Sold.Sale.Lines.Single();
        await till.Till.Stock.CountAsync(manager, [(line.ProductId, 2_000)]);
        await till.Till.SyncOnceAsync();
        await box.KillAsync();
        var id = Guid.CreateVersion7();
        await till.Till.Returns.RefundAsync(manager, found, new(id, [new(line.Id, 1_000)], TenderKinds.Momo, "Dented"));
        if (reachedProvider)
        {
            await box.StartAsync();
            using var refund = JsonDocument.Parse(await till.OneAsync("SELECT payload FROM refund"));
            // The box got the upload, but the till stopped before saving even an attempt.
            await till.Till.Client.SendRefundAsync(new(id, manager.Session.Token, refund.RootElement));
            await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == "/refund")));
            await box.KillAsync();
        }
        Assert.Equal("0", await till.OneAsync("SELECT attempts FROM refund WHERE accepted_at IS NULL AND result IS NULL"));
        await database.RestoreAsync();
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("manual", await database.OneAsync("SELECT status FROM payment_refund"));
        Assert.Contains("may already have been sent", await database.OneAsync("SELECT failure_reason FROM payment_refund"));
        Assert.Equal(reachedProvider ? 1 : 0, provider.Asked.Count(a => a.Path == "/refund"));
        Assert.Equal("3000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_recovers_only_unaffected_items_and_keeps_skipped_items_for_review(bool allSkipped)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, original) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var later = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var first = await till.ReadyAsync("Yaw Boateng", "1357");
        var second = await later.ReadyAsync("Yaw Boateng", "1357");
        var products = (await database.RowsAsync("SELECT id FROM product ORDER BY id LIMIT 2")).Select(Guid.Parse).ToArray();
        var skus = await database.RowsAsync("SELECT sku FROM product ORDER BY id LIMIT 2");
        await database.RunAsync(
            $"""
            WITH delivery AS (
              INSERT INTO stock_document (org_id, branch_id, device_id, actor_id, kind, occurred_at, content_hash, payload)
              SELECT org_id, branch_id, id, '{first.UserId}', 'receipt', now() - interval '1 day', repeat('a',64), jsonb_build_object()
              FROM device WHERE id = '{original.Scope.DeviceId}' RETURNING *
            )
            INSERT INTO stock_movement (org_id, branch_id, document_id, product_id, reason, quantity_thousandths, unit_cost, occurred_at)
            SELECT d.org_id, d.branch_id, d.id, p.id, 'receipt', 3000, 250000, d.occurred_at
            FROM delivery d JOIN product p ON p.org_id = d.org_id WHERE p.id IN ('{products[0]}','{products[1]}')
            """
        );
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var id = await till.Till.Stock.CountAsync(first, [(products[0], 1_000), (products[1], 500)]);
        await till.Till.SyncOnceAsync();
        await later.Till.Stock.CountAsync(
            second,
            allSkipped ? [(products[0], 2_000), (products[1], 3_000)] : [(products[0], 2_000)]
        );
        await later.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await till.Till.Stock.ListAsync(first)).Status);
        Assert.Equal("sent", Assert.Single(await later.Till.Stock.ListAsync(second)).Status);

        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await later.RestartAsync();
        await later.Till.SyncOnceAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        var replay = Assert.Single(await till.Till.Stock.ListAsync(first));
        Assert.Equal(("review", "SUPERSEDED"), (replay.Status, replay.Code));
        Assert.Contains(skus[0], replay.Reason);
        Assert.Equal(allSkipped, replay.Reason!.Contains(skus[1]));
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));

        // Lose the answer. The next upload must report the original decision, including unchanged lines.
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE stock_document SET accepted_at = NULL"));
        await till.Till.SyncOnceAsync();
        Assert.Equal(replay, Assert.Single(await till.Till.Stock.ListAsync(first)));
        Assert.Equal(
            ["2000", allSkipped ? "3000" : "500"],
            await database.RowsAsync(
                "SELECT sum(quantity_thousandths) FROM stock_movement GROUP BY product_id ORDER BY product_id"
            )
        );
        Assert.Equal(
            allSkipped ? [] : new[] { "-625000", "625000" },
            await database.RowsAsync(
                $"""
                SELECT l.amount FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
                WHERE e.source_id = '{id}' ORDER BY l.amount
                """
            )
        );
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM audit_log WHERE entity_id = '{id}'"));
    }
}
