using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class CustomerMergeAccountingTests
{
    [Fact]
    public async Task Merging_a_debt_of_interest_alone_does_not_make_interest_earn_interest()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var duplicate = Guid.Parse(await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var winner = Guid.CreateVersion7();
        var actor = Guid.Parse(await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var office = new CommandContext(org, "test") { ActorId = actor };
        var now = DateTimeOffset.UtcNow;
        var chargeDate = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-1);
        await db.RunAsync(
            $"""
            UPDATE org SET credit_interest_bps=1000, credit_terms_days=0, loyalty_enabled=false WHERE id='{org}';
            INSERT INTO customer(id,org_id,name,phone) VALUES ('{winner}','{org}','Keep Customer','0205556677');
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,occurred_at)
            VALUES ('{org}','{duplicate}','charge',1000000,'{chargeDate:O}');
            """
        );
        var upkeep = new AccountUpkeep(shop.Commands, db.Source);
        Assert.Equal(1, await upkeep.PostDueAsync(office, duplicate, now, default));
        Assert.Equal(
            "100000",
            await db.OneAsync($"SELECT amount FROM credit_entry WHERE customer_id='{duplicate}' AND kind='interest'")
        );
        await new AccountPayments(shop.Commands).RecordAsync(
            office,
            Guid.CreateVersion7(),
            duplicate,
            "cash",
            1_000_000,
            null,
            default
        );
        await using var box = await Box.StartAsync(db);
        await MergeAsync(box, duplicate);
        Assert.Equal("100000", await db.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id='{winner}'"));
        Assert.Equal(0, await upkeep.PostDueAsync(office, winner, now.AddMonths(3), default));
        Assert.Equal(
            "0",
            await db.OneAsync($"SELECT count(*) FROM credit_entry WHERE customer_id='{winner}' AND kind='interest'")
        );
    }

    [Fact]
    public async Task A_lost_till_payment_acknowledgement_replays_after_the_customer_is_merged()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var duplicate = Guid.Parse(await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var winner = Guid.CreateVersion7();
        await db.RunAsync($"INSERT INTO customer(id,org_id,name,phone) VALUES ('{winner}','{org}','Keep Customer','0205556677')");
        var session = await register.SignInAsync(shop, db, "Efua Mensah", "1234");
        var payment = new AccountPayment(
            org,
            session.Id,
            DateTimeOffset.UtcNow,
            Guid.CreateVersion7(),
            duplicate,
            Guid.CreateVersion7(),
            "cash",
            50_000,
            null
        );
        var upload = new AccountPaymentEvent(1, AccountPaymentEvent.Recorded, payment);
        var payments = new AccountPayments(shop.Commands);
        Assert.False((await payments.AcceptAsync(register.Scope, upload, session.Token, "test", default)).Replayed);
        await using var box = await Box.StartAsync(db);
        await MergeAsync(box, duplicate);
        var replay = await payments.AcceptAsync(register.Scope, upload, session.Token, "test", default);
        Assert.True(replay.Replayed);
        Assert.Equal(winner, replay.CustomerId);
        var changed = upload with { Payment = payment with { Amount = payment.Amount + 100 } };
        Assert.Equal(
            "CONFLICT",
            (
                await Assert.ThrowsAsync<RuleException>(() =>
                    payments.AcceptAsync(register.Scope, changed, session.Token, "test", default)
                )
            ).Code
        );
        Assert.Equal(
            "1|1|0",
            await db.OneAsync(
                $"SELECT concat_ws('|',(SELECT count(*) FROM credit_entry WHERE id='{payment.Id}'),(SELECT count(*) FROM journal_entry WHERE source='credit' AND source_id='{payment.Id}'),(SELECT coalesce(sum(amount),0) FROM journal_line WHERE entry_id IN (SELECT id FROM journal_entry WHERE source='credit' AND source_id='{payment.Id}')))"
            )
        );
    }

    private static async Task MergeAsync(Box box, Guid duplicate)
    {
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
    }
}
