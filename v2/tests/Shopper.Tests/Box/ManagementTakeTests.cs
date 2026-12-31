using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementTakeTests
{
    [Fact]
    public async Task Shared_count_sheet_recounts_rejects_stale_drafts_and_posts_once()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await db.RunAsync("UPDATE product SET archived_at=now() WHERE sku NOT IN ('MILO-400','TOMATO')");
        await db.RunAsync(
            """
            WITH delivery AS (
              INSERT INTO stock_document (org_id, branch_id, device_id, actor_id, kind, occurred_at, content_hash, payload)
              SELECT d.org_id, d.branch_id, d.id, (SELECT id FROM "user" WHERE org_id=d.org_id LIMIT 1), 'receipt', now() - interval '1 day', repeat('a',64), '{}'::jsonb
              FROM device d LIMIT 1 RETURNING *
            )
            INSERT INTO stock_movement (org_id, branch_id, document_id, product_id, reason, quantity_thousandths, unit_cost, occurred_at)
            SELECT org_id, branch_id, id, (SELECT id FROM product WHERE sku='MILO-400'), 'receipt', 3000, 250000, occurred_at FROM delivery
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var branch = await db.OneAsync("SELECT id FROM branch LIMIT 1");
        var takes = await client.DeskAsync("takes", "", "", 0, owner.Token);
        var start = takes.Actions.Single(x => x.Key == "start");
        var fields = start.Fields.ToDictionary(x => x.Key, x => x.Value);
        fields["branch"] = branch;
        fields["category"] = "";
        var id = Guid.CreateVersion7();
        await client.SubmitAsync(new DeskEdit("takes", "start", id, "", "", fields), owner.Token);
        var take = Assert.Single((await client.DeskAsync("takes", "", "", 0, owner.Token)).Rows, x => x.Id == id.ToString());
        var post = take.Actions.Single(x => x.Key == "post");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("takes", post.Key, Guid.CreateVersion7(), take.Id, take.Version, new()), owner.Token)
        );
        var sheet = await client.DeskAsync("sheet", "", "", 0, owner.Token);
        Assert.Equal(2, sheet.Rows.Count);
        var first = sheet.Rows.Single(x => x.Detail.Contains("MILO-400", StringComparison.Ordinal));
        var second = sheet.Rows.Single(x => x.Detail.Contains("TOMATO", StringComparison.Ordinal));
        var before = await db.OneAsync("SELECT count(*) FROM stock_movement");
        var count = first.Actions.Single(x => x.Key == "count");
        await client.SubmitAsync(
            new DeskEdit("sheet", count.Key, Guid.CreateVersion7(), first.Id, first.Version, new() { ["quantity"] = "1" }),
            owner.Token
        );
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("sheet", count.Key, Guid.CreateVersion7(), first.Id, first.Version, new() { ["quantity"] = "3" }),
                owner.Token
            )
        );
        var refreshed = (await client.DeskAsync("sheet", "", "", 0, owner.Token)).Rows.Single(x => x.Id == first.Id);
        await client.SubmitAsync(
            new DeskEdit(
                "sheet",
                count.Key,
                Guid.CreateVersion7(),
                refreshed.Id,
                refreshed.Version,
                new() { ["quantity"] = "2" }
            ),
            owner.Token
        );
        await client.SubmitAsync(
            new DeskEdit("sheet", "count", Guid.CreateVersion7(), second.Id, second.Version, new() { ["quantity"] = "0" }),
            owner.Token
        );
        Assert.Equal(before, await db.OneAsync("SELECT count(*) FROM stock_movement"));
        take = (await client.DeskAsync("takes", "", "", 0, owner.Token)).Rows.Single(x => x.Id == id.ToString());
        var request = new DeskEdit("takes", "post", Guid.CreateVersion7(), take.Id, take.Version, new());
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        Assert.Equal("posted", await db.OneAsync($"SELECT status FROM stock_take WHERE id='{id}'"));
        Assert.Equal("2000", await db.OneAsync("SELECT coalesce(sum(quantity_thousandths),0) FROM stock_movement"));
        Assert.Equal("0", await db.OneAsync("SELECT coalesce(sum(amount),0) FROM journal_line"));
        Assert.Equal(
            ["inventory|-250000", "shrinkage|250000"],
            await db.RowsAsync(
                """
                SELECT concat_ws('|',a.system_key,l.amount) FROM journal_line l
                JOIN ledger_account a ON a.id=l.account_id JOIN journal_entry e ON e.id=l.entry_id
                WHERE e.source='stock' ORDER BY 1
                """
            )
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM stock_document WHERE kind='count'"));
    }

    [Fact]
    public async Task Cancelling_an_open_take_never_moves_stock()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var start = (await client.DeskAsync("takes", "", "", 0, owner.Token)).Actions.Single(x => x.Key == "start");
        var fields = start.Fields.ToDictionary(x => x.Key, x => x.Value);
        fields["branch"] = await db.OneAsync("SELECT id FROM branch LIMIT 1");
        fields["category"] = "";
        var before = await db.OneAsync("SELECT count(*) FROM stock_movement");
        var id = Guid.CreateVersion7();
        await client.SubmitAsync(new DeskEdit("takes", "start", id, "", "", fields), owner.Token);
        var take = (await client.DeskAsync("takes", "", "", 0, owner.Token)).Rows.Single(x => x.Id == id.ToString());
        Assert.Contains(take.Actions, x => x.Key == "cancel");
        await client.SubmitAsync(
            new DeskEdit("takes", "cancel", Guid.CreateVersion7(), take.Id, take.Version, new()),
            owner.Token
        );
        Assert.Equal("cancelled", await db.OneAsync($"SELECT status FROM stock_take WHERE id='{id}'"));
        Assert.Equal(before, await db.OneAsync("SELECT count(*) FROM stock_movement"));
    }
}
