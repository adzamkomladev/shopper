using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class StockQueueTests
{
    [Fact]
    public async Task Offline_goods_and_count_survive_restart_and_a_lost_answer_with_one_balanced_stock_posting()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var cashier = await till.SignInAsync("Efua Mensah", "1234");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        await database.RunAsync(
            $"""
            WITH delivery AS (
              INSERT INTO stock_document (org_id, branch_id, device_id, actor_id, kind, occurred_at, content_hash, payload)
              SELECT org_id, branch_id, id, '{manager.UserId}', 'receipt', now() - interval '1 day', repeat('a',64), jsonb_build_object()
              FROM device LIMIT 1 RETURNING *
            )
            INSERT INTO stock_movement (org_id, branch_id, document_id, product_id, reason, quantity_thousandths, unit_cost, occurred_at)
            SELECT org_id, branch_id, id, '{product}', 'receipt', 3000, 250000, occurred_at FROM delivery
            """
        );
        await box.KillAsync();
        var stock = till.Till.Stock;
        Assert.Equal("FORBIDDEN", await RefusedAsync(() => stock.CountAsync(cashier, [(product, 1_000)])));
        Assert.Equal("INVALID_DOCUMENT", await RefusedAsync(() => stock.CountAsync(manager, [])));
        Assert.Equal("INVALID_DOCUMENT", await RefusedAsync(() => stock.ReceiveAsync(manager, [(product, 0)])));
        Assert.Equal("INVALID_DOCUMENT", await RefusedAsync(() => stock.CountAsync(manager, [(product, 1), (product, 2)])));
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM stock_document"));
        await stock.ReceiveAsync(manager, [(product, 2_500)], "Auntie Esi", "INV-1");
        var count = await stock.CountAsync(manager, [(product, 4_000)]);
        Assert.Equal("2", await till.OneAsync("SELECT count(*) FROM till_audit WHERE command = 'stock.document.queue'"));
        await till.RestartAsync();
        Assert.Equal(
            ["count|queued", "receipt|queued"],
            (await till.Till.Stock.ListAsync(manager)).Select(r => $"{r.Kind}|{r.Status}")
        );
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        var answer = await till.OneAsync($"SELECT result FROM stock_document WHERE id = '{count}'");
        Assert.Contains("\"before\":5500", answer);
        Assert.Contains("\"delta\":-1500", answer);
        await database.RevokeAsync("stock.write");
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE stock_document SET accepted_at = NULL, result = NULL"));
        await till.Till.SyncOnceAsync();
        Assert.Equal(answer, await till.OneAsync($"SELECT result FROM stock_document WHERE id = '{count}'"));
        Assert.All(await till.Till.Stock.ListAsync(manager), r => Assert.Equal("sent", r.Status));
        Assert.Equal(
            "2",
            await database.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command IN ('stock.receipt.accept','stock.count.accept')"
            )
        );
        Assert.Equal("4000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal(
            ["inventory|-375000", "shrinkage|375000"],
            await database.RowsAsync(
                """
                SELECT concat_ws('|', a.system_key, l.amount) FROM journal_line l
                JOIN ledger_account a ON a.id = l.account_id JOIN journal_entry e ON e.id = l.entry_id
                WHERE e.source = 'stock' ORDER BY 1
                """
            )
        );
        await database.GrantAsync("stock.write");
        await till.Till.Stock.CountAsync(manager, [(product, 6_034_000_120_024_000L)]);
        await till.Till.Stock.ReceiveAsync(manager, [(product, 1_000)]);
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 1), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(
            "AMOUNT_INVALID",
            await till.OneAsync("SELECT blocked_code FROM stock_document WHERE blocked_code IS NOT NULL")
        );
        var changed = JsonNode.Parse(await till.OneAsync($"SELECT payload FROM stock_document WHERE id = '{count}'"))!;
        changed["lines"]![0]!["countedThousandths"] = 99;
        var reply = await till.Till.Client.SendStockAsync(new(count, manager.Session.Token, changed.Deserialize<JsonElement>()));
        Assert.Equal("CONFLICT", reply.Rejected!.Code);
        Assert.Equal("5000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
    }

    [Fact]
    public async Task A_later_count_or_a_revoked_permission_blocks_the_whole_document_and_leaves_a_reason()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var next = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var first = await till.ReadyAsync("Yaw Boateng", "1357");
        var products = (await database.RowsAsync("SELECT id FROM product ORDER BY id LIMIT 2")).Select(Guid.Parse).ToArray();
        await till.Till.Stock.CountAsync(first, [(products[0], 1_000), (products[1], 500)]);
        var second = await next.ReadyAsync("Yaw Boateng", "1357");
        await next.Till.Stock.CountAsync(second, [(products[0], 2_000)]);
        var older = DateTimeOffset.Parse(await till.OneAsync("SELECT created_at FROM stock_document"));
        var later = DateTimeOffset.Parse(await next.OneAsync("SELECT created_at FROM stock_document"));
        Assert.True(later > older);
        await next.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await next.Till.Stock.ListAsync(second)).Status);
        await till.Till.SyncOnceAsync();
        var rejected = Assert.Single(await till.Till.Stock.ListAsync(first));
        Assert.Equal("SUPERSEDED", rejected.Code);
        Assert.Contains("Recount every item", rejected.Reason);
        await till.Till.Stock.ReceiveAsync(first, [(products[0], 1_000)]);
        await database.RevokeAsync("stock.write");
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 2), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(["FORBIDDEN", "SUPERSEDED"], (await till.Till.Stock.ListAsync(first)).Select(r => r.Code));
        Assert.Equal("2000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM stock_document"));
    }

    [Fact]
    public async Task A_forged_document_cannot_change_the_user_scope_or_kind_and_replay_still_needs_proof()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        var count = await till.Till.Stock.CountAsync(manager, [(product, 0)]);
        var document = JsonNode.Parse(await till.OneAsync("SELECT payload FROM stock_document"))!;
        var proof = manager.Session.Token;
        Assert.Equal("INVALID_SESSION", (await SendAsync("not the proof")).Rejected!.Code);
        document["orgId"] = Guid.CreateVersion7().ToString();
        Assert.Equal("INVALID_DOCUMENT", (await SendAsync(proof)).Rejected!.Code);
        document.AsObject().Remove("orgId");
        document["kind"] = "receipt";
        Assert.Equal("INVALID_DOCUMENT", (await SendAsync(proof)).Rejected!.Code);
        document["kind"] = "count";
        document["actorId"] = Guid.CreateVersion7().ToString();
        Assert.Equal("INVALID_SESSION", (await SendAsync(proof)).Rejected!.Code);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_document"));
        document["actorId"] = manager.UserId.ToString();
        var accepted = (await SendAsync(proof)).Accepted!;
        Assert.Equal(0, Assert.Single(accepted.Lines).Delta);
        Assert.Equal("INVALID_SESSION", (await SendAsync("wrong")).Rejected!.Code);
        await till.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM stock_document"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_movement"));

        Task<StockReply> SendAsync(string token) =>
            till.Till.Client.SendStockAsync(new(count, token, document.Deserialize<JsonElement>()));
    }

    [Fact]
    public async Task A_backup_from_before_sign_in_cannot_authorize_the_lost_delivery()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.ReceiveAsync(manager, [(product, 2_500)]);
        await till.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        var replay = Assert.Single(await till.Till.Stock.ListAsync(manager));
        Assert.Equal(("rejected", "INVALID_SESSION"), (replay.Status, replay.Code));
        Assert.Contains("Enter the delivery again", replay.Reason);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_document"));
    }

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
