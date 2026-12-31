using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class BranchPriceWindowTests
{
    [Fact]
    public async Task Changing_a_branch_override_changes_only_that_branch()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await db.RunAsync(
            """
            INSERT INTO price (org_id, product_id, branch_id, amount, valid_from)
            SELECT p.org_id, p.id, b.id, 640000, now() - interval '1 minute'
            FROM product p JOIN branch b ON b.org_id=p.org_id WHERE p.sku='MILO-400'
            """
        );
        var global = await db.OneAsync(
            "SELECT amount FROM price WHERE branch_id IS NULL AND product_id=(SELECT id FROM product WHERE sku='MILO-400') ORDER BY valid_from DESC LIMIT 1"
        );
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        await OnItsThread(await till.LeaveAsync(), "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D3, KeyModifiers.Ctrl);
            window.Type("MILO-400");
            See(window, "Milo tin 400 g MILO-400 64.00 each", Role.Option);
            window.Key(Keys.Enter);
            See(window, "This branch’s own price");
            window.TypeInto("New price, GH₵", "65.00");
            window.TypeInto("Reason", "Delivery cost");
            window.Key(Keys.Enter);
            window.WaitFor(
                () =>
                    db.OneAsync(
                            "SELECT amount FROM price WHERE branch_id IS NOT NULL AND product_id=(SELECT id FROM product WHERE sku='MILO-400') ORDER BY valid_from DESC LIMIT 1"
                        )
                        .GetAwaiter()
                        .GetResult() == "650000",
                20,
                "branch price"
            );
        });
        Assert.Equal(
            global,
            await db.OneAsync(
                "SELECT amount FROM price WHERE branch_id IS NULL AND product_id=(SELECT id FROM product WHERE sku='MILO-400') ORDER BY valid_from DESC LIMIT 1"
            )
        );
    }
}
