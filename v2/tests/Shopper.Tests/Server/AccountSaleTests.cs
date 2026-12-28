using System.Text.Json;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Sales to a customer: who they are linked to, what goes on account, and what points they earn and spend.</summary>
public sealed class AccountSaleTests
{
    private static async Task<(Database Database, Shop Shop)> OpenAsync()
    {
        var database = await Database.CreateAsync(Accounts.Dump);
        return (database, new Shop(database));
    }

    private static Task<AcceptedSale> SellAsync(Shop shop, SaleEvent sale) =>
        shop.AcceptAsync(sale, Accounts.Register, Accounts.Proof);

    [Fact]
    public async Task Sales_on_account_and_in_points_leave_the_rows_v1_left()
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        foreach (var sale in Accounts.Sales)
            await SellAsync(shop, sale);
        foreach (var sale in Accounts.Sales)
            await SellAsync(shop, sale); // sent again after a lost answer

        foreach (var name in (string[])["customers", "sales", "tenders", "holds"])
            Assert.Equal(Accounts.Expected(name), await Accounts.ActualAsync(database, name));
        // The recording goes on to payments and refunds; those rows are checked where they are made.
        Assert.Equal(
            Accounts.Expected("credit").Where(r => r.Contains("|charge|")),
            await Accounts.ActualAsync(database, "credit")
        );
        Assert.Equal(
            Accounts.Expected("loyalty").Where(r => !r.Contains("|reverse|")),
            await Accounts.ActualAsync(database, "loyalty")
        );
        Assert.Equal(
            Accounts.Expected("journal").Where(r => r.StartsWith("sale|")),
            await Accounts.ActualAsync(database, "journal")
        );
        Assert.Equal(
            ["customer.sale.create"],
            await database.RowsAsync($"SELECT command FROM audit_log WHERE entity_id = '{Accounts.WalkIn}'")
        );
        Assert.Equal(
            ["Kofi Asante"],
            await database.RowsAsync(
                $"SELECT DISTINCT payload->>'name' FROM store_change WHERE entity = 'customer' AND entity_id = '{Accounts.WalkIn}'"
            )
        );
    }

    [Theory]
    [InlineData("another customer's hold")]
    [InlineData("more than was held")]
    [InlineData("no hold")]
    [InlineData("a hold already spent")]
    public async Task An_account_payment_without_its_own_hold_is_refused(string how)
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        var sale = Accounts.Sales.First();
        var id = sale.Sale.Tenders[0].Id;
        await database.RunAsync(
            how switch
            {
                "another customer's hold" => $"""
                    INSERT INTO customer (id, org_id, name, phone) VALUES (uuidv7(), '{Accounts.Register.OrgId}', 'Yaa', '0200000001');
                    UPDATE account_hold SET customer_id = (SELECT id FROM customer WHERE name = 'Yaa') WHERE id = '{id}'
                    """,
                "more than was held" => $"UPDATE account_hold SET amount = 100 WHERE id = '{id}'",
                "no hold" => $"DELETE FROM account_hold WHERE id = '{id}'",
                _ => $"UPDATE account_hold SET status = 'consumed' WHERE id = '{id}'",
            }
        );

        var refused = await Assert.ThrowsAsync<RuleException>(() => SellAsync(shop, sale));

        Assert.Equal("INVALID_PAYMENT", refused.Code);
        Assert.Equal(["0"], await database.RowsAsync("SELECT count(*) FROM sale"));
    }

    [Fact]
    public async Task A_sale_to_a_merged_customer_belongs_to_the_one_they_became()
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        var sale = Accounts.Sales.ElementAt(2);
        await database.RunAsync(
            $"""
            INSERT INTO customer (id, org_id, name, phone, archived_at, merged_into_id)
            VALUES ('{Accounts.WalkIn}', '{Accounts.Register.OrgId}', 'Old Kofi', '0245556667', now(), '{Accounts.Business}')
            """
        );
        await SellAsync(shop, sale);
        Assert.Equal([Accounts.Business.ToString()], await database.RowsAsync("SELECT customer_id FROM sale"));
        Assert.Equal(["Old Kofi"], await database.RowsAsync($"SELECT name FROM customer WHERE id = '{Accounts.WalkIn}'"));
    }

    [Fact]
    public async Task A_customer_of_another_shop_is_refused_and_a_broken_one_links_nobody()
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        var sale = Accounts.Sales.ElementAt(2);
        await database.RunAsync(
            $"""
            INSERT INTO customer (id, org_id, name, phone)
            SELECT '{Accounts.WalkIn}', id, 'Elsewhere', '0245556667' FROM org WHERE id <> '{Accounts.Register.OrgId}' LIMIT 1
            """
        );
        Assert.Equal("INVALID_REFERENCE", (await Assert.ThrowsAsync<RuleException>(() => SellAsync(shop, sale))).Code);

        // A genuine sale is never lost to a customer record the server cannot read.
        var broken = new SaleCustomer(Guid.CreateVersion7(), "Kofi", "not a phone", "individual", null, null);
        await SellAsync(shop, sale with { Sale = sale.Sale with { Customer = broken } });
        Assert.Equal(["null"], await database.RowsAsync("SELECT customer_id FROM sale"));
    }

    [Fact]
    public async Task A_tier_changes_what_later_sales_earn()
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        await database.RunAsync(
            $"INSERT INTO loyalty_tier (org_id, name, min_spend, earn_bps) VALUES ('{Accounts.Register.OrgId}', 'Gold', 200000, 500)"
        );
        foreach (var sale in Accounts.Sales.Take(2))
            await SellAsync(shop, sale);
        // GHS 24 at 1%, then, now a Gold customer, the GHS 19 paid in money at 5%.
        Assert.Equal(
            ["100|24", "500|95"],
            await database.RowsAsync(
                "SELECT concat_ws('|', rate_bps, points) FROM loyalty_entry WHERE sale_id IS NOT NULL AND reason = 'earn' ORDER BY 1"
            )
        );
    }

    [Fact]
    public async Task A_payment_onto_the_account_is_taken_once_and_posted()
    {
        var (database, shop) = await OpenAsync();
        await using var _ = database;
        foreach (var sale in Accounts.Sales)
            await SellAsync(shop, sale);
        var upload = Accounts.Element(Accounts.Data["payment"]).Deserialize(ContractsJson.Default.AccountPaymentUpload)!;
        var payments = new AccountPayments(shop.Commands);
        var first = await payments.AcceptAsync(Accounts.Register, upload.Payment, upload.Proof, "test", CancellationToken.None);
        var again = await payments.AcceptAsync(Accounts.Register, upload.Payment, upload.Proof, "test", CancellationToken.None);
        Assert.Equal((false, true), (first.Replayed, again.Replayed));
        Assert.Equal(
            Accounts.Expected("credit").Where(r => !r.Contains("|credit_note|")),
            await Accounts.ActualAsync(database, "credit")
        );
        Assert.Equal(
            Accounts.Expected("journal").Where(r => !r.StartsWith("refund|")),
            await Accounts.ActualAsync(database, "journal")
        );
    }
}
