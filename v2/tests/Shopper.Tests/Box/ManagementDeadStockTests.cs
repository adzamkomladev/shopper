using Shopper.Application.Checkout;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementDeadStockTests
{
    [Fact]
    public async Task Dead_stock_uses_the_selected_day_and_thirty_day_window_with_branch_scope_and_latest_cost()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        var sale = await counter.PayAsync(new Payment("cash", 700_000));
        var register = counter.Cashier.Register;
        await database.RunAsync(
            $"""
            INSERT INTO product(org_id,sku,name,base_unit,tax_class_id,archived_at)
            SELECT '{register.OrgId}',v.sku,v.sku,'each',t.id,CASE WHEN v.sku='DEAD-ARCHIVED' THEN now() END
            FROM tax_class t CROSS JOIN (VALUES ('DEAD-OLD'),('DEAD-RECENT'),('DEAD-NEVER'),
                ('DEAD-ARCHIVED'),('DEAD-ZERO'),('DEAD-HIDDEN')) v(sku)
            WHERE t.org_id='{register.OrgId}' AND t.code='standard';
            WITH b AS (INSERT INTO branch(org_id,store_id,name,code)
                SELECT org_id,store_id,'Hidden branch','DEAD-HIDDEN' FROM branch WHERE id='{register.BranchId}' RETURNING id)
            INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths,occurred_at)
            SELECT '{register.OrgId}',b.id,p.id,'adjustment',1000,'2026-09-01T12:00:00Z'
            FROM b,product p WHERE p.org_id='{register.OrgId}' AND p.sku='DEAD-HIDDEN';
            INSERT INTO member_branch(org_id,member_id,branch_id)
            SELECT m.org_id,m.id,'{register.BranchId}' FROM member m JOIN "user" u ON u.id=m.user_id AND u.org_id=m.org_id
            WHERE u.email='ama@makola.test';
            DELETE FROM role_permission WHERE role_id=(SELECT id FROM role WHERE name='cashier')
              AND permission_id=(SELECT id FROM permission WHERE code='report.read');
            INSERT INTO stock_document(id,org_id,branch_id,device_id,actor_id,kind,occurred_at,content_hash,payload)
            SELECT uuidv7(),'{register.OrgId}','{register.BranchId}','{register.DeviceId}',u.id,'receipt',now(),repeat('0',64),jsonb_build_object()
            FROM "user" u WHERE u.org_id='{register.OrgId}' AND u.email='ama@makola.test';
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            SELECT '{register.OrgId}','{register.BranchId}',p.id,d.id,'receipt',2000,50000,'2026-09-01T12:00:00Z'
            FROM product p JOIN stock_document d ON d.org_id=p.org_id WHERE p.org_id='{register.OrgId}' AND p.sku IN
                ('DEAD-OLD','DEAD-RECENT','DEAD-NEVER','DEAD-ARCHIVED');
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            SELECT '{register.OrgId}','{register.BranchId}',p.id,d.id,'receipt',1000,70000,'2026-09-15T12:00:00Z'
            FROM product p JOIN stock_document d ON d.org_id=p.org_id WHERE p.org_id='{register.OrgId}' AND p.sku='DEAD-OLD';
            INSERT INTO stock_movement(org_id,branch_id,product_id,sale_id,reason,quantity_thousandths,occurred_at)
            SELECT '{register.OrgId}','{register.BranchId}',p.id,'{sale}','sale',-1000,
                CASE WHEN p.sku='DEAD-OLD' THEN '2026-10-01T12:00:00Z'::timestamptz ELSE '2026-10-02T00:00:00Z'::timestamptz END
            FROM product p WHERE p.org_id='{register.OrgId}' AND p.sku IN ('DEAD-OLD','DEAD-RECENT');
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            SELECT '{register.OrgId}','{register.BranchId}',p.id,d.id,'receipt',1000,990000,'2026-11-01T00:00:00Z'
            FROM product p JOIN stock_document d ON d.org_id=p.org_id WHERE p.org_id='{register.OrgId}' AND p.sku='DEAD-OLD';
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var report = await client.DeskAsync("dead-stock", "DEAD-", "2026-10-31", 0, owner.Token);
        var old = Assert.Single(report.Rows, row => row.Detail.Contains("DEAD-OLD"));
        Assert.Contains("14.00", old.Amount);
        var never = Assert.Single(report.Rows, row => row.Detail.Contains("DEAD-NEVER"));
        Assert.Contains("10.00", never.Amount);
        Assert.DoesNotContain(report.Rows, row => row.Detail.Contains("DEAD-RECENT"));
        Assert.DoesNotContain(report.Rows, row => row.Detail.Contains("DEAD-ARCHIVED"));
        Assert.DoesNotContain(report.Rows, row => row.Detail.Contains("DEAD-ZERO"));
        Assert.DoesNotContain(report.Rows, row => row.Detail.Contains("DEAD-HIDDEN"));
        Assert.Contains("24.00", report.Description);
        var sixty = await client.DeskAsync("dead-stock", "DEAD-", "2026-11-30", 0, owner.Token, days: 60);
        Assert.Equal(60, sixty.Days);
        Assert.Contains(sixty.Rows, row => row.Detail.Contains("DEAD-OLD"));
        Assert.DoesNotContain(sixty.Rows, row => row.Detail.Contains("DEAD-RECENT"));
        var ninetyBefore = await client.DeskAsync("dead-stock", "DEAD-", "2026-12-29", 0, owner.Token, days: 90);
        Assert.Equal(90, ninetyBefore.Days);
        Assert.DoesNotContain(ninetyBefore.Rows, row => row.Detail.Contains("DEAD-OLD"));
        var ninety = await client.DeskAsync("dead-stock", "DEAD-", "2026-12-30", 0, owner.Token, days: 90);
        Assert.Contains(ninety.Rows, row => row.Detail.Contains("DEAD-OLD"));
        Assert.Contains(ninety.Rows, row => row.Detail.Contains("DEAD-NEVER"));
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("dead-stock", "", "2026-10-31", 0, owner.Token, days: 45));
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("dead-stock", "", "2026-10-31", 0, cashier.Token));
    }
}
