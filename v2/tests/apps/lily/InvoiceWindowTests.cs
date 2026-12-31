using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class InvoiceWindowTests
{
    [Fact]
    public async Task Invoice_requires_the_buyers_tax_number_before_attaching_the_customer()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync();
        await OnItsThread(await till.LeaveAsync(), "Efua Mensah Cashier", "1234", window =>
        {
            window.Key(Keys.F2);
            window.Type(WebCounter.Milo);
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            window.Key(Keys.I, KeyModifiers.Alt);
            See(window, "Create invoice");
            window.Type("Kofi Asare");
            See(window, "Kofi Asare 0205556677", Role.Option);
            window.Key(Keys.Enter);
            See(window, "Invoice details");
            NothingToTripOn(window);
            window.Key(Keys.Enter);
            See(window, "Enter a TIN for the invoice.");
            window.Type("C0087654321");
            window.Key(Keys.Enter);
            See(window, "Edit Kofi Asare");
            window.Key(Keys.Enter, KeyModifiers.Ctrl);
            window.Settle();
            window.Key(Keys.F5);
            See(window, "Next customer");
            var sent = Until.TrueAsync(async () => await db.OneAsync("SELECT count(*) FROM sale") == "1");
            window.WaitFor(() => sent.IsCompleted, 22, "the invoice to reach the box");
            sent.GetAwaiter().GetResult();
        });
        Assert.Equal("C0087654321", await db.OneAsync("SELECT payload->'customer'->>'tin' FROM sale"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM customer WHERE name='Kofi Asare'"));
    }
}
