using Shopper.Application.Checkout;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementAccountsReportTests
{
    [Fact]
    public async Task Posted_sale_appears_in_accounts_statements_tax_and_fiscal_on_its_day_only()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(db);
        await counter.ScanAsync(WebCounter.Milo);
        var sale = await counter.PayAsync(new Payment("cash", 700_000));
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await db.RunAsync(
            """
            DELETE FROM role_permission WHERE role_id=(SELECT id FROM role WHERE name='cashier')
              AND permission_id IN (SELECT id FROM permission WHERE code IN ('ledger.read','tax.read'));
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var today = day.ToString("yyyy-MM-dd");
        var yesterday = day.AddDays(-1).ToString("yyyy-MM-dd");
        var posted = long.Parse(
            await db.OneAsync(
                $"""
                SELECT coalesce(sum(l.amount),0) FROM journal_line l JOIN journal_entry e ON e.id=l.entry_id AND e.org_id=l.org_id
                JOIN ledger_account a ON a.id=l.account_id AND a.org_id=l.org_id
                WHERE e.source_id='{sale}' AND a.system_key='cash_drawer'
                """
            )
        );
        Assert.Equal(689_000, posted);
        var accounts = await client.DeskAsync("finance", "Cash", today, 0, owner.Token);
        Assert.Contains(accounts.Rows, row => row.Amount == Money.Format(posted));
        var previous = await client.DeskAsync("finance", "Cash", yesterday, 0, owner.Token);
        Assert.DoesNotContain(previous.Rows, row => row.Amount == Money.Format(posted));
        var statements = await client.DeskAsync("statements", "", today, 0, owner.Token);
        var assets = Assert.Single(statements.Rows, row => row.Title == "Assets");
        Assert.Equal(Money.Format(posted), assets.Amount);
        var before = await client.DeskAsync("statements", "", yesterday, 0, owner.Token);
        Assert.Equal(Money.Format(0), Assert.Single(before.Rows, row => row.Title == "Assets").Amount);
        var tax = long.Parse(
            await db.OneAsync(
                $"""
                SELECT coalesce(-sum(l.amount),0) FROM journal_line l JOIN journal_entry e ON e.id=l.entry_id AND e.org_id=l.org_id
                JOIN ledger_account a ON a.id=l.account_id AND a.org_id=l.org_id WHERE e.source_id='{sale}' AND a.system_key='vat'
                """
            )
        );
        Assert.True(tax > 0);
        Assert.Contains(Money.Format(tax), (await client.DeskAsync("tax", "", today, 0, owner.Token)).Description);
        Assert.Contains("No tax postings", (await client.DeskAsync("tax", "", yesterday, 0, owner.Token)).Description);
        var invoice = await db.OneAsync($"SELECT invoice_number FROM fiscal_doc WHERE sale_id='{sale}'");
        var fiscal = Assert.Single((await client.DeskAsync("fiscal", invoice, today, 0, owner.Token)).Rows);
        Assert.Equal("pending", fiscal.Amount);
        Assert.Empty((await client.DeskAsync("fiscal", invoice, yesterday, 0, owner.Token)).Rows);
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        foreach (var section in new[] { "finance", "statements", "tax", "fiscal" })
            await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync(section, "", today, 0, cashier.Token));
    }

    [Fact]
    public async Task Stock_adjustment_posts_once_and_is_visible_in_audited_history()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(db);
        var register = counter.Cashier.Register;
        await db.RunAsync(
            $"""
            INSERT INTO stock_document(id,org_id,branch_id,device_id,actor_id,kind,occurred_at,content_hash,payload)
            SELECT uuidv7(),'{register.OrgId}','{register.BranchId}','{register.DeviceId}',u.id,'receipt',now()-interval '1 hour',repeat('0',64),jsonb_build_object()
            FROM "user" u WHERE u.org_id='{register.OrgId}' AND u.email='ama@makola.test';
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            SELECT '{register.OrgId}','{register.BranchId}',p.id,d.id,'receipt',3000,72500,now()-interval '1 hour'
            FROM product p JOIN stock_document d ON d.org_id=p.org_id WHERE p.org_id='{register.OrgId}' AND p.sku='MILO-400';
            DELETE FROM role_permission WHERE role_id=(SELECT id FROM role WHERE name='cashier')
              AND permission_id IN (SELECT id FROM permission WHERE code IN ('stock.write','audit.read'));
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("stock", "MILO-400", "", 0, owner.Token)).Rows);
        var action = Assert.Single(row.Actions, a => a.Key == "adjust");
        var values = action.Fields.ToDictionary(f => f.Key, f => f.Value);
        values["quantity"] = "1";
        values["cause"] = "damaged";
        values["reference"] = "damaged-day4";
        var edit = new DeskEdit("stock", "adjust", Guid.CreateVersion7(), row.Id, row.Version, values);
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            "-1000",
            await db.OneAsync($"SELECT quantity_thousandths FROM stock_movement WHERE document_id='{edit.RequestId}'")
        );
        Assert.Equal(
            "1|0|145000",
            await db.OneAsync(
                $"""
                SELECT concat_ws('|',count(DISTINCT e.id),sum(l.amount),sum(abs(l.amount))) FROM journal_entry e
                JOIN journal_line l ON l.org_id=e.org_id AND l.entry_id=e.id WHERE e.source_id='{edit.RequestId}'
                """
            )
        );
        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var audit = await client.DeskAsync("audit", "management.change", today, 0, owner.Token);
        Assert.Contains(audit.Rows, r => r.Title.Contains("adjust") && r.Detail.Contains("Ama"));
        var prior = await client.DeskAsync(
            "audit",
            "management.change",
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd"),
            0,
            owner.Token
        );
        Assert.Empty(prior.Rows);
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("audit", "", today, 0, cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(edit with { RequestId = Guid.CreateVersion7() }, cashier.Token)
        );
    }
}
