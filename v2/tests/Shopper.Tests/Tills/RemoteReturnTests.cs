using CushtyUI;
using Shopper.Desktop.Returns;
using Shopper.Domain;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class RemoteReturnTests
{
    [Fact]
    public async Task A_manager_answers_elsewhere_and_the_cashier_finishes_the_exact_return_with_no_PIN()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var settings = await till.Till.Settings.ReadAsync();
        await till.Till.Settings.SaveAsync(manager, settings.Value with { RequirePinForReturns = true }, settings.Revision);
        var cashier = await till.SignInAsync("Efua Mensah", "1234");
        var receipt = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!;
        await till.Till.SyncOnceAsync();
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "yaw@makola.test", password = "makola-manager" });
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            window.Key(Keys.P, KeyModifiers.Alt);
            See(window, "Choose a sale");
            window.Key(Keys.Enter);
            See(window, "Return goods", Role.Button);
            window.Key(Keys.E, KeyModifiers.Alt);
            See(window, "A manager has to allow this return.");
            window.Type("Damaged tin");
            window.Key(Keys.R, KeyModifiers.Alt);
            See(window, "Ask a manager");
            window.Key(Keys.A, KeyModifiers.Alt);
            See(window, "Waiting for a manager.");
            window.Key(Keys.F5);
            NothingToTripOn(window);
            var id = db.OneAsync("SELECT id FROM approval_request").GetAwaiter().GetResult();
            var inbox = browser.ReadAsync("/manage/approvals").GetAwaiter().GetResult();
            Assert.Contains(receipt.Header.ReceiptNumber!, inbox);
            Assert.Contains("Damaged tin", inbox);
            Assert.Contains("Milo tin 400 g", inbox);
            Assert.Contains("\"method\":\"cash\"", System.Net.WebUtility.HtmlDecode(inbox));
            Assert.Contains("Efua Mensah", inbox);
            browser.PostAsync($"/manage/approvals/{id}", new { decision = "approved" }).GetAwaiter().GetResult();
            window.Key(Keys.A, KeyModifiers.Alt);
            See(window, "Approved. Press F5 to refund.");
            Assert.Empty(window.FindAll("A manager has to allow this return."));
            NothingToTripOn(window);
            window.Key(Keys.F5);
            See(window, "Give back in cash");
        });
        Assert.Equal(
            "1",
            await db.OneAsync(
                "SELECT count(*) FROM approval_request a JOIN refund r ON r.id=a.consumed_by AND r.approver_id=a.decided_by"
            )
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='refund'"));
    }
}
