using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class CustomerMergePaymentRoundingTests
{
    [Fact]
    public async Task Browser_payment_open_before_merge_rounds_against_the_winners_balance()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var duplicate = Guid.Parse(await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var winner = Guid.CreateVersion7();
        var payment = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO customer(id,org_id,name,phone) VALUES ('{winner}','{register.Scope.OrgId}','Keep Customer','0205556677');
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,occurred_at) VALUES ('{register.Scope.OrgId}','{duplicate}','charge',346080,now());
            """
        );
        await using var box = await Box.StartAsync(db);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Equal(System.Net.HttpStatusCode.OK, await browser.StatusAsync($"/customers?customer={duplicate}"));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("customers", "Kofi", "", 0, owner.Token)).Rows, r =>
            r.Id == duplicate.ToString()
        );
        await client.SubmitAsync(
            new DeskEdit(
                "customers",
                "merge",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new() { ["phone"] = "0205556677", ["name"] = "Keep Customer" }
            ),
            owner.Token
        );
        await browser.PostAsync(
            $"/customers/{duplicate}/payments",
            new
            {
                id = payment,
                amount = "34.61",
                method = "cash",
                reference = "",
            }
        );
        Assert.Equal(
            "-346080",
            await db.OneAsync($"SELECT amount FROM credit_entry WHERE id='{payment}' AND customer_id='{winner}'")
        );
        Assert.Equal("0", await db.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id='{winner}'"));
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM journal_entry WHERE source='credit' AND source_id='{payment}'")
        );
        Assert.Equal(
            "0",
            await db.OneAsync(
                $"SELECT coalesce(sum(amount),0) FROM journal_line WHERE entry_id IN (SELECT id FROM journal_entry WHERE source='credit' AND source_id='{payment}')"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE command='customer.payment' AND payload->>'entryId'='{payment}'"
            )
        );
    }
}
