using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementStockTests
{
    [Fact]
    public async Task Receipt_and_count_use_the_supplier_and_latest_cost_once()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskView> Read(string section, string search = "") =>
            await client.DeskAsync(section, search, "", 0, owner.Token);
        async Task Add(string section, Dictionary<string, string> input)
        {
            var action = Assert.Single((await Read(section)).Actions, item => item.Key == "add");
            var values = action.Fields.ToDictionary(field => field.Key, field => field.Value);
            foreach (var item in input)
                values[item.Key] = item.Value;
            await client.SubmitAsync(new DeskEdit(section, "add", Guid.CreateVersion7(), "", "", values), owner.Token);
        }
        await Add(
            "suppliers",
            new()
            {
                ["name"] = "Day 4 supplier",
                ["phone"] = "",
                ["email"] = "",
            }
        );
        await Add(
            "catalogue",
            new()
            {
                ["sku"] = "DAY4-STOCK",
                ["name"] = "Day 4 stock",
                ["price"] = "10",
                ["barcode"] = "",
            }
        );
        var row = Assert.Single((await Read("stock", "DAY4-STOCK")).Rows);
        var receive = Assert.Single(row.Actions, action => action.Key == "receive");
        var fields = receive.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["quantity"] = "3";
        fields["cost"] = "7.25";
        fields["reference"] = "delivery-1";
        fields["supplier"] = Assert
            .Single(receive.Fields.Single(field => field.Key == "supplier").Options!, option => option.Label == "Day 4 supplier")
            .Value;
        var receipt = new DeskEdit("stock", "receive", Guid.CreateVersion7(), row.Id, row.Version, fields);
        await client.SubmitAsync(receipt, owner.Token);
        await client.SubmitAsync(receipt, owner.Token);
        row = Assert.Single((await Read("stock", "DAY4-STOCK")).Rows);
        var count = Assert.Single(row.Actions, action => action.Key == "count");
        fields = count.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["quantity"] = "2";
        fields["reference"] = "count-1";
        var adjustment = new DeskEdit("stock", "count", Guid.CreateVersion7(), row.Id, row.Version, fields);
        await client.SubmitAsync(adjustment, owner.Token);
        await client.SubmitAsync(adjustment, owner.Token);
        var id = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku='DAY4-STOCK'"));
        Assert.Equal(
            "receipt:3000,count:-1000",
            await database.OneAsync(
                $"SELECT string_agg(reason || ':' || quantity_thousandths, ',' ORDER BY quantity_thousandths DESC) FROM stock_movement WHERE org_id='{register.Scope.OrgId}' AND product_id='{id}'"
            )
        );
        Assert.Equal(
            "145000",
            await database.OneAsync(
                $"SELECT coalesce(sum(l.amount),0) FROM journal_line l JOIN journal_entry e ON e.id=l.entry_id AND e.org_id=l.org_id JOIN ledger_account a ON a.id=l.account_id AND a.org_id=l.org_id WHERE e.org_id='{register.Scope.OrgId}' AND e.source_id IN ('{receipt.RequestId}','{adjustment.RequestId}') AND a.system_key='inventory'"
            )
        );
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT sum(l.amount) FROM journal_line l JOIN journal_entry e ON e.id=l.entry_id AND e.org_id=l.org_id WHERE e.org_id='{register.Scope.OrgId}' AND e.source_id IN ('{receipt.RequestId}','{adjustment.RequestId}')"
            )
        );
    }

    [Fact]
    public async Task Searching_a_recovered_count_by_an_applied_sku_still_shows_its_skipped_items()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var id = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO stock_document(id,org_id,branch_id,device_id,actor_id,kind,occurred_at,content_hash,payload,skipped_product_ids)
            SELECT '{id}','{register.Scope.OrgId}','{register.Scope.BranchId}','{register.Scope.DeviceId}',u.id,'count',now(),repeat('0',64),
              jsonb_build_object('reference','recovered','lines',jsonb_build_array(
                jsonb_build_object('productId',applied.id,'countedThousandths',2000),
                jsonb_build_object('productId',skipped.id,'countedThousandths',3000))),ARRAY[skipped.id]
            FROM "user" u,product applied,product skipped WHERE u.org_id='{register.Scope.OrgId}' AND u.email='ama@makola.test'
              AND applied.org_id=u.org_id AND applied.sku='MILO-400' AND skipped.org_id=u.org_id AND skipped.sku='VOLTIC-500'
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("records", "MILO-400", "", 0, owner.Token)).Rows, item =>
            item.Id == id.ToString()
        );
        Assert.Contains("MILO-400", row.Detail);
        Assert.Contains("VOLTIC-500", row.Detail);
        Assert.Contains("VOLTIC-500", row.Amount);
        Assert.Contains("skipped", row.Amount, StringComparison.OrdinalIgnoreCase);
    }
}
