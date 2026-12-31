using Shopper.Application.Customers;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Customers on a native till: usable at once, offline too, and the server hears about them later.</summary>
public sealed class LocalCustomerTests
{
    private const string Milo = "6034000120024";
    private static readonly CustomerFields Kojo = new(" Kojo Antwi ", "+233 24 700 8000", "individual", null, null);

    [Fact]
    public async Task A_customer_added_offline_is_on_the_sale_and_then_on_the_server()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        await box.KillAsync();

        var made = await till.Till.Customers.CreateAsync(efua, Kojo);
        Assert.Equal(("Kojo Antwi", "0247008000", true), (made.Fields.Name, made.Fields.Phone, made.Pending));
        Assert.Equal(made.Id, Assert.Single(await till.Till.Customers.FindAsync(efua, "024 700 8000")).Id);
        Assert.Equal(made.Id, Assert.Single(await till.Till.Customers.FindAsync(efua, "antwi")).Id);

        // The customer may come before the first scan.
        var named = await till.Counter.AttachAsync(efua, made.Id);
        Assert.Equal("Kojo Antwi", named.Customer!.Name);
        var edited = await till.Till.Customers.EditAsync(efua, made, made.Fields with { Name = "Kojo A. Antwi" });
        Assert.True(edited.Pending);
        Assert.NotNull((await till.SellAsync(efua, Milo, 1_000_000)).Receipt);

        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal(
            "Kojo A. Antwi|0247008000|2",
            await database.OneAsync($"SELECT concat_ws('|', name, phone, version) FROM customer WHERE id = '{made.Id}'")
        );
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM sale WHERE customer_id = '{made.Id}'"));
        Assert.False(Assert.Single(await till.Till.Customers.FindAsync(efua, "0247008000")).Pending);
        Assert.Equal(0, till.Till.Status.Pending);
        Assert.NotEqual(0, (await till.Till.Store.ReadAsync(OlderTillTests.Verify)).Count);
    }

    [Fact]
    public async Task An_edit_made_offline_survives_what_the_office_changed_meanwhile()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await till.Till.Customers.EditAsync(efua, esi, esi.Fields with { Phone = "0200000001" });
        await new CustomerCommands(shop.Commands).UpdateAsync(
            new CommandContext(till.Till.Register.OrgId, "test"),
            esi.Id,
            esi.Fields with
            {
                Name = "Esi Quaye Mensah",
            },
            default
        );

        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();

        Assert.Equal(
            "Esi Quaye Mensah|0200000001",
            await database.OneAsync($"SELECT concat_ws('|', name, phone) FROM customer WHERE id = '{esi.Id}'")
        );
        var here = Assert.Single(await till.Till.Customers.FindAsync(efua, "0200000001"));
        Assert.Equal(("Esi Quaye Mensah", false), (here.Fields.Name, here.Pending));
    }

    [Fact]
    public async Task A_form_left_open_does_not_undo_what_the_office_changed_under_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var shown = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await new CustomerCommands(shop.Commands).UpdateAsync(
            new CommandContext(till.Till.Register.OrgId, "test"),
            shown.Id,
            shown.Fields with
            {
                Phone = "0200000009",
            },
            default
        );
        await till.Till.SyncOnceAsync();

        await till.Till.Customers.EditAsync(efua, shown, shown.Fields with { Name = "Esi Quaye" });
        await till.Till.SyncOnceAsync();
        Assert.Equal(
            "Esi Quaye|0200000009",
            await database.OneAsync($"SELECT concat_ws('|', name, phone) FROM customer WHERE id = '{shown.Id}'")
        );
    }

    [Fact]
    public async Task A_held_sale_waits_while_the_next_customer_is_served()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        await Assert.ThrowsAsync<RuleException>(() => till.Counter.HoldAsync(efua, null));

        var basket = await till.Counter.ScanAsync(efua, Milo);
        await till.Counter.PayAsync(efua, basket, TestTill.Cash(100_000));
        Assert.Empty((await till.Counter.HoldAsync(efua, " Red cap ")).Quote.Lines);
        Assert.NotNull((await till.SellAsync(efua, Milo, 1_000_000)).Receipt);
        await till.RestartAsync();

        var held = Assert.Single(await till.Counter.HeldAsync(efua));
        Assert.Equal(("Red cap", 1, 100_000L), (held.Name, held.Items, held.Paid));
        await till.Counter.ScanAsync(efua, Milo);
        var busy = await Assert.ThrowsAsync<RuleException>(() => till.Counter.RecallAsync(efua, held.Id));
        Assert.Equal("DRAFT_BUSY", busy.Code);
        await till.Counter.EmptyAsync(efua);
        var back = await till.Counter.RecallAsync(efua, held.Id);
        Assert.Equal((1, 100_000L), (back.Quote.Lines.Count, back.Tenders.Sum(t => t.Amount)));
        Assert.Empty(await till.Counter.HeldAsync(efua));
    }
}
