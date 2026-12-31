using Shopper.Application.Checkout;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementValuationTests
{
    [Fact]
    public async Task Valuation_uses_latest_branch_cost_flags_unknowns_and_excludes_other_branches()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("cash", 700_000));
        var register = counter.Cashier.Register;
        await SeedAsync(database, register.OrgId, register.BranchId, register.DeviceId);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var valuation = await client.DeskAsync("valuation", "", "", 0, owner.Token);
        var milk = Assert.Single(valuation.Rows, row => row.Detail.Contains("MILO-400"));
        Assert.Contains("3", milk.Detail);
        Assert.Contains("12.00", milk.Amount);
        var archived = Assert.Single(valuation.Rows, row => row.Detail.Contains("DAY4-ARCHIVED"));
        Assert.Contains("5.00", archived.Amount);
        var negative = Assert.Single(valuation.Rows, row => row.Detail.Contains("DAY4-NEGATIVE"));
        Assert.Contains("negative", negative.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.00", negative.Amount);
        var noCost = Assert.Single(valuation.Rows, row => row.Detail.Contains("DAY4-NOCOST"));
        Assert.Contains("cost", noCost.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.00", noCost.Amount);
        Assert.DoesNotContain(valuation.Rows, row => row.Detail.Contains("DAY4-ZERO"));
        Assert.DoesNotContain(valuation.Rows, row => row.Detail.Contains("DAY4-HIDDEN"));
        Assert.DoesNotContain(valuation.Rows, row => row.Detail.Contains("OTHER-SHOP-ONLY"));
        Assert.Contains("17.00", valuation.Description);
        var filtered = await client.DeskAsync("valuation", "MILO-400", "", 0, owner.Token);
        Assert.Single(filtered.Rows);
        Assert.Contains("12.00", filtered.Description);
        var byBranch = await client.DeskAsync("valuation", "Makola Junction", "", 0, owner.Token);
        Assert.Equal(4, byBranch.Rows.Count);
        Assert.Contains("17.00", byBranch.Description);
        var hidden = await client.DeskAsync("valuation", "Hidden branch", "", 0, owner.Token);
        Assert.Empty(hidden.Rows);
        Assert.Contains("0.00", hidden.Description);
        var stock = await client.DeskAsync("stock", "DAY4-NEGATIVE", "", 0, owner.Token);
        var row = Assert.Single(stock.Rows);
        Assert.DoesNotContain("GH₵ -", row.Detail);
        Assert.Contains("negative", row.Detail, StringComparison.OrdinalIgnoreCase);
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        Assert.DoesNotContain((await client.DeskAsync("", "", "", 0, cashier.Token)).Sections, section =>
            section.Value == "valuation"
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("valuation", "", "", 0, cashier.Token));
    }

    [Fact]
    public async Task Movement_history_shows_receipts_adjustments_and_sale_in_newest_first_order()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("cash", 700_000));
        var register = counter.Cashier.Register;
        await SeedAsync(database, register.OrgId, register.BranchId, register.DeviceId);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var history = await client.DeskAsync("movements", "MILO-400", "", 0, owner.Token);
        Assert.Equal(4, history.Rows.Count);
        Assert.Contains("sale", history.Rows[0].Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("adjustment", history.Rows[1].Detail, StringComparison.OrdinalIgnoreCase);
        Assert.All(history.Rows.Skip(2), row => Assert.Contains("receipt", row.Detail, StringComparison.OrdinalIgnoreCase));
        Assert.All(history.Rows, row => Assert.Contains("MILO-400", row.Detail));
    }

    private static Task SeedAsync(Database database, Guid org, Guid branch, Guid device) =>
        database.RunAsync(
            $"""
            INSERT INTO product(org_id,sku,name,base_unit,tax_class_id,archived_at)
            SELECT '{org}',v.sku,v.name,'each',t.id,CASE WHEN v.sku='DAY4-ARCHIVED' THEN now() END
            FROM tax_class t CROSS JOIN (VALUES ('DAY4-ARCHIVED','Archived'),('DAY4-NEGATIVE','Negative'),
              ('DAY4-NOCOST','No cost'),('DAY4-ZERO','Zero'),('DAY4-HIDDEN','Hidden')) v(sku,name)
            WHERE t.org_id='{org}' AND t.code='standard';
            WITH b AS (INSERT INTO branch(org_id,store_id,name,code) SELECT org_id,store_id,'Hidden branch','BR02' FROM branch WHERE id='{branch}' RETURNING id)
            INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths)
            SELECT '{org}',b.id,p.id,'adjustment',1000 FROM b,product p WHERE p.org_id='{org}' AND p.sku='DAY4-HIDDEN';
            INSERT INTO org(name,slug) VALUES('Other valuation shop','valuation-other');
            INSERT INTO tax_class(org_id,code,name) SELECT id,'standard','Standard' FROM org WHERE slug='valuation-other';
            INSERT INTO store(org_id,name) SELECT id,'Other store' FROM org WHERE slug='valuation-other';
            INSERT INTO branch(org_id,store_id,name) SELECT org_id,id,'Other branch' FROM store WHERE name='Other store';
            INSERT INTO product(org_id,sku,name,base_unit,tax_class_id)
            SELECT org_id,'OTHER-SHOP-ONLY','Other shop item','each',id FROM tax_class WHERE org_id=(SELECT id FROM org WHERE slug='valuation-other');
            INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths)
            SELECT p.org_id,b.id,p.id,'adjustment',1000 FROM product p JOIN branch b ON b.org_id=p.org_id WHERE p.sku='OTHER-SHOP-ONLY';
            INSERT INTO member_branch(org_id,member_id,branch_id)
            SELECT m.org_id,m.id,'{branch}' FROM member m JOIN "user" u ON u.id=m.user_id AND u.org_id=m.org_id WHERE u.email='ama@makola.test';
            DELETE FROM role_permission WHERE role_id=(SELECT id FROM role WHERE name='cashier')
              AND permission_id=(SELECT id FROM permission WHERE code='stock.read');
            INSERT INTO stock_document(id,org_id,branch_id,device_id,actor_id,kind,occurred_at,content_hash,payload)
            SELECT uuidv7(),'{org}','{branch}','{device}',u.id,'receipt',now()-v.age,repeat('0',64),jsonb_build_object('sku',v.sku)
            FROM "user" u CROSS JOIN (VALUES ('MILO-400',interval '4 hours'),('MILO-400',interval '3 hours'),
              ('DAY4-ARCHIVED',interval '2 hours'),('DAY4-NEGATIVE',interval '2 hours')) v(sku,age)
            WHERE u.org_id='{org}' AND u.email='ama@makola.test';
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            SELECT d.org_id,d.branch_id,p.id,d.id,'receipt',CASE WHEN p.sku='MILO-400' AND d.occurred_at>now()-interval '3 hours 30 minutes' THEN 2000 ELSE 1000 END,
              CASE WHEN p.sku='MILO-400' AND d.occurred_at<now()-interval '3 hours 30 minutes' THEN 20000 WHEN p.sku='MILO-400' THEN 40000 WHEN p.sku='DAY4-ARCHIVED' THEN 50000 ELSE 20000 END,d.occurred_at
            FROM stock_document d JOIN product p ON p.org_id=d.org_id AND p.sku=d.payload->>'sku' WHERE d.org_id='{org}';
            INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths,occurred_at)
            SELECT '{org}','{branch}',p.id,'adjustment',CASE p.sku WHEN 'MILO-400' THEN 1000 WHEN 'DAY4-NEGATIVE' THEN -2000 ELSE 2000 END,now()-interval '1 hour'
            FROM product p WHERE p.org_id='{org}' AND p.sku IN ('MILO-400','DAY4-NEGATIVE','DAY4-NOCOST');
            """
        );
}
