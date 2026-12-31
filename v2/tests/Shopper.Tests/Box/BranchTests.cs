using System.Net;
using Shopper.Application.Checkout;
using Shopper.Domain.Refunds;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>A branch assignment takes effect on the next request, including with an open register cookie.</summary>
public sealed class BranchTests
{
    [Fact]
    public async Task Account_history_keeps_the_balance_without_linking_to_a_receipt_at_another_branch()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var customer = await counter.CustomerAsync(limit: 1_000_000);
        await counter.ScanAsync(WebCounter.Milo);
        var sale = (await counter.PayAsync(new Payment("credit", 689_000)))!.Value;
        var receipt = await database.OneAsync("SELECT receipt_number FROM sale");
        await using var box = await Box.StartAsync(database);
        using var browser = await SignInAsync(box);
        var path = $"/customers?customer={customer}";
        Assert.Contains(sale.ToString(), await browser.ReadAsync(path));

        await MoveAsync(database);
        var history = await browser.ReadAsync(path);
        Assert.DoesNotContain(sale.ToString(), history);
        Assert.Contains(receipt, history);
        Assert.Contains("\"amount\":689000", history);
    }

    [Fact]
    public async Task The_sales_list_totals_and_receipt_follow_a_manager_to_their_new_branch()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        var sale = (await counter.PayAsync(new Payment("cash", 700_000)))!.Value;
        var line = Guid.Parse(await database.OneAsync("SELECT id FROM sale_line"));
        var order = new RefundOrder(Guid.CreateVersion7(), sale, [new ReturnedLine(line, 1000)], "cash", "Dented");
        var refund = await counter.Refunds.RefundAsync(counter.Cashier, order, default);
        var receipt = await database.OneAsync("SELECT receipt_number FROM sale");
        await using var box = await Box.StartAsync(database);
        using var browser = await SignInAsync(box);
        var all = await browser.ReadAsync("/sales");
        Assert.Contains(receipt, all);
        Assert.Contains("\"takings\":689000", all);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync($"/sales/{sale}"));
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync($"/refunds/{refund}"));

        await MoveAsync(database);
        var scoped = await browser.ReadAsync("/sales");
        Assert.DoesNotContain(receipt, scoped);
        Assert.Contains("\"takings\":0", scoped);
        Assert.Contains("\"count\":0", scoped);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync($"/sales/{sale}"));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync($"/refunds/{refund}"));
    }

    [Fact]
    public async Task Only_the_assigned_branch_appears_and_can_be_enrolled()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var browser = await SignInAsync(box);
        await MoveAsync(database);
        var hidden = new { branchId = register.Scope.BranchId, name = "Elsewhere" };
        await browser.PostAsync("/tills/code", hidden);
        await browser.PostAsync("/checkout/register", hidden);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM device_enrollment"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM device"));
        var tills = await browser.ReadAsync("/tills");
        Assert.DoesNotContain("Till 1", tills);
        Assert.DoesNotContain(hidden.branchId.ToString(), tills);
        Assert.DoesNotContain(hidden.branchId.ToString(), await browser.ReadAsync("/checkout"));
        Assert.Contains("Kaneshie", tills);

        var branchId = await database.OneAsync("SELECT id FROM branch WHERE code = 'BR02'");
        await browser.PostAsync("/tills/code", new { branchId });
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM device_enrollment WHERE branch_id = '{branchId}'"));
    }

    [Fact]
    public async Task A_browser_cannot_keep_selling_at_the_previous_branch()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var browser = await SignInAsync(box);
        await browser.PostAsync("/checkout/register", new { branchId = register.Scope.BranchId, name = "Old register" });
        await browser.PostAsync("/checkout/lines", new { code = WebCounter.Milo });
        var before = await database.OneAsync("SELECT revision FROM register_basket");
        Assert.Equal("1", before);
        await MoveAsync(database);
        await browser.PostAsync("/checkout/lines", new { code = WebCounter.Milo });
        Assert.Equal(before, await database.OneAsync("SELECT revision FROM register_basket"));
        Assert.DoesNotContain("Old register", await browser.ReadAsync("/checkout"));
    }

    private static async Task<Browser> SignInAsync(Box box)
    {
        var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        return browser;
    }

    private static Task MoveAsync(Database database) =>
        database.RunAsync(
            """
            WITH other AS (
              INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR02' FROM branch
              RETURNING id, org_id
            )
            INSERT INTO member_branch (org_id, member_id, branch_id)
            SELECT m.org_id, m.id, other.id FROM other JOIN member m ON m.org_id = other.org_id
            JOIN "user" u ON u.org_id = m.org_id AND u.id = m.user_id WHERE u.email = 'ama@makola.test'
            """
        );
}
