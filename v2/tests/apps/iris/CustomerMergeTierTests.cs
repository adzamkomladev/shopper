using Shopper.Contracts;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class CustomerMergeTierTests
{
    [Fact]
    public async Task Successive_customer_merges_keep_the_first_customers_spending_for_tier_earnings()
    {
        await using var db = await Database.CreateAsync(Accounts.Dump);
        var shop = new Shop(db);
        var org = Accounts.Register.OrgId;
        var owner = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var third = Guid.CreateVersion7();
        var password = PasswordHash.Create("merge-owner-password");
        await db.RunAsync(
            $"""
            INSERT INTO "user" (id,org_id,email,name,email_verified) VALUES ('{owner}','{org}','merge-owner@test.invalid','Owner',true);
            INSERT INTO account (org_id,account_id,provider_id,user_id,password) VALUES ('{org}','{owner}','credential','{owner}','{password}');
            INSERT INTO member (org_id,organization_id,user_id,role_id)
            SELECT '{org}','{org}','{owner}',id FROM role WHERE org_id='{org}' AND name='superadmin';
            INSERT INTO customer (id,org_id,name,phone) VALUES ('{second}','{org}','Second Customer','0205556677'),('{third}','{org}','Final Customer','0205556688');
            INSERT INTO loyalty_tier (org_id,name,min_spend,earn_bps) VALUES ('{org}','Gold',200000,500)
            """
        );
        await shop.AcceptAsync(Accounts.Sales.First(), Accounts.Register, Accounts.Proof);
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("merge-owner@test.invalid", "merge-owner-password", "");
        async Task Merge(Guid id, string search, string name, string phone)
        {
            var row = Assert.Single((await client.DeskAsync("customers", search, "", 0, login.Token)).Rows, r =>
                r.Id == id.ToString()
            );
            await client.SubmitAsync(
                new DeskEdit(
                    "customers",
                    "merge",
                    Guid.CreateVersion7(),
                    row.Id,
                    row.Version,
                    new() { ["name"] = name, ["phone"] = phone }
                ),
                login.Token
            );
        }
        await Merge(Accounts.Business, "Esi", "Second Customer", "0205556677");
        await Merge(second, "Second", "Final Customer", "0205556688");
        var next = Accounts.Sales.ElementAt(1);
        next = next with
        {
            Sale = next.Sale with { Tenders = [new SaleTender(Guid.CreateVersion7(), TenderKinds.Cash, next.Sale.Total)] },
        };
        await shop.AcceptAsync(next, Accounts.Register, Accounts.Proof);
        Assert.Equal(
            third.ToString(),
            await db.OneAsync($"SELECT customer_id FROM sale WHERE id='{Accounts.Sales.ElementAt(1).Sale.Id}'")
        );
        Assert.Equal(
            "500|100",
            await db.OneAsync(
                $"SELECT concat_ws('|',rate_bps,points) FROM loyalty_entry WHERE customer_id='{third}' AND sale_id='{Accounts.Sales.ElementAt(1).Sale.Id}' AND reason='earn'"
            )
        );
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='customer.merge'"));
    }
}
