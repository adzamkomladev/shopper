using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>The shift pages over HTTP, with exactly the fields they send.</summary>
public sealed class ShiftPageTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_cashier_counts_blind_and_a_manager_closes_it_with_their_pin(bool reports, bool history)
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        if (!reports)
            await database.RunAsync(
                """
                DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code = 'report.read')
                  AND role_id = (SELECT role_id FROM member m JOIN "user" u ON u.id = m.user_id WHERE u.email = 'ama@makola.test')
                """
            );
        if (!history)
            await database.RunAsync(
                "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code = 'shift.read')"
            );
        await using var box = await Box.StartAsync(database);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.DoesNotContain("\"shift\":{", await browser.ReadAsync("/shifts"));
        var branch = await database.OneAsync("SELECT id FROM branch LIMIT 1");
        await browser.PostAsync("/checkout/register", new { branchId = branch, name = "Mine" });

        await browser.PostAsync("/shifts", new { @float = "200.00" });
        var shiftId = await database.OneAsync("SELECT id FROM browser_shift");
        await browser.PostAsync(
            "/shifts/moves",
            new
            {
                id = Guid.CreateVersion7(),
                shiftId,
                kind = "drop",
                amount = "50",
                reason = "",
            }
        );
        // Without the right to read reports, asking for the X says nothing about what the drawer should hold.
        var blind = await browser.ReadAsync("/shifts?x=true");
        if (!reports)
        {
            Assert.Contains("\"totals\":null", WebUtility.HtmlDecode(blind));
            Assert.DoesNotContain("1500000", blind);
        }

        var counts = new Dictionary<string, int> { ["1000000"] = 1 };
        await browser.PostAsync(
            "/shifts/count",
            new
            {
                shiftId,
                counts,
                card = "0",
                momo = "0",
            }
        );
        Assert.Equal("declared", await database.OneAsync("SELECT status FROM browser_shift"));
        var counted = WebUtility.HtmlDecode(await browser.ReadAsync("/shifts"));
        if (reports)
            Assert.Contains("\"variance\":-500000", counted);
        else
        {
            Assert.DoesNotContain("1500000", counted);
            Assert.DoesNotContain("-500000", counted);
            Assert.Contains("\"variances\":null", counted);
        }
        Assert.Contains("\"counted\":true", counted);
        var managerId = await database.OneAsync("SELECT id FROM \"user\" WHERE name = 'Yaw Boateng'");
        Assert.Contains(
            "That PIN is not right",
            await browser.PostAsync(
                "/shifts/close",
                new
                {
                    shiftId,
                    managerId,
                    pin = "0000",
                }
            )
        );

        var report = await browser.PostAsync(
            "/shifts/close",
            new
            {
                shiftId,
                managerId,
                pin = "1357",
            }
        );

        if (!history)
        {
            Assert.DoesNotContain(shiftId, report);
            Assert.Equal(HttpStatusCode.Forbidden, await browser.StatusAsync($"/shifts/{shiftId}"));
            return;
        }
        Assert.Contains("Yaw Boateng", report);
        Assert.Equal("1500000|1000000", await database.OneAsync("SELECT expected_cash || '|' || declared_cash FROM shift"));
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync($"/shifts/{shiftId}"));
        using var elsewhere = new Browser(box.Address);
        await elsewhere.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Equal(reports ? HttpStatusCode.OK : HttpStatusCode.NotFound, await elsewhere.StatusAsync($"/shifts/{shiftId}"));
    }
}
