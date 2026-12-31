using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>The checkout form over HTTP, with exactly the fields the page sends and no others.</summary>
public sealed class ChargePageTests
{
    [Fact]
    public async Task The_checkout_form_sells()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        var branch = await database.OneAsync("SELECT id FROM branch LIMIT 1");
        await browser.PostAsync("/checkout/register", new { branchId = branch, name = "Mine" });
        await browser.PostAsync("/checkout/lines", new { code = WebCounter.Milo });

        await browser.PostAsync(
            "/checkout/charge",
            new
            {
                basketId = await database.OneAsync("SELECT id FROM register_basket"),
                revision = 1,
                method = "cash",
                received = "70",
                approvalCode = "",
                last4 = "",
                phone = "",
                network = "mtn",
                points = "0",
            }
        );

        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
    }

    /// <summary>The page leads with what is awaited, 34.608 shown as 34.61, and rounds nothing: no cash is in the sale.</summary>
    [Fact]
    public async Task The_page_says_how_much_momo_is_awaited()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        paystack.Say("/transaction/verify/", "ongoing");
        await using var box = await Box.StartAsync(database, paystack.Address);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        var branch = await database.OneAsync("SELECT id FROM branch LIMIT 1");
        await browser.PostAsync("/checkout/register", new { branchId = branch, name = "Mine" });
        await browser.PostAsync("/checkout/lines", new { code = WebCounter.Tomatoes });

        await browser.PostAsync(
            "/checkout/charge",
            new
            {
                basketId = await database.OneAsync("SELECT id FROM register_basket"),
                revision = 1,
                method = "momo",
                received = "34.61",
                approvalCode = "",
                last4 = "",
                phone = "0241234567",
                network = "mtn",
                points = "0",
            }
        );

        var props = await browser.ReadAsync("/checkout");
        Assert.Contains("\"awaited\":346080,", props);
        Assert.Contains("\"rounding\":0,", props);
    }
}
