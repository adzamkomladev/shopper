using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>A signed-in cashier at a browser register of the demo shop.</summary>
public sealed class WebCounter(Database database, DemoRegister register, CommandRunner commands, MomoPayments momo)
{
    public const string Milo = "6034000120024";

    /// <summary>1.236 kg of tomatoes from the counter scale, 34.608.</summary>
    public const string Tomatoes = "2000001012369";

    public Cashier Cashier { get; private set; } = null!;
    public BrowserPricing Pricing { get; } = new(commands, database.Source, "test");
    public BrowserCheckout Checkout { get; } = new(commands, "test");
    public BrowserCounter People { get; } = new(commands, "test");
    public BrowserCharge Charges { get; } = new(commands, momo, "test");
    public BrowserRefunds Refunds { get; } = new(commands, database.Source, "test");
    public BrowserShifts Shifts { get; } = new(commands, "test");
    public BrowserShiftClose Closing { get; } = new(commands, database.Source, "test");
    public AccountPayments Accounts { get; } = new(commands);

    public static async Task<WebCounter> OpenAsync(Database database, MomoWorker? worker = null, string who = "Efua Mensah")
    {
        var (shop, register) = await DemoRegister.CreateAsync(database, browser: true);
        var commands = worker?.Commands ?? shop.Commands;
        var momo = worker?.Payments
            ?? new MomoPayments(
                commands,
                new MomoGateways(new Paystack(new PaystackSettings(null, null, PaystackSettings.Live)))
            );
        var counter = new WebCounter(database, register, commands, momo);
        await counter.SignInAsync(shop, who, who.StartsWith("Yaw", StringComparison.Ordinal) ? "1357" : "1234");
        return counter;
    }

    public async Task SignInAsync(Shop shop, string who, string pin)
    {
        var session = await register.SignInAsync(shop, database, who, pin);
        Cashier = new Cashier(register.Scope, session.UserId, session.Id, session.Token);
    }

    public async Task<(Basket Basket, Quote Quote)> ReadAsync()
    {
        var open = await OpenBasketAsync();
        return (open.Basket, open.Quote);
    }

    public async Task<OpenBasket> OpenBasketAsync()
    {
        await using var db = await database.Source.OpenConnectionAsync();
        return await OpenBasket.ReadAsync(db, Cashier, default);
    }

    /// <summary>The shift this register has open, or counted and waiting for a manager.</summary>
    public async Task<BrowserShift?> ShiftAsync()
    {
        await using var db = await database.Source.OpenConnectionAsync();
        return await ShiftBook.FindAsync(db, Cashier.Register, default);
    }

    public async Task<ShiftTotals> TotalsAsync()
    {
        await using var db = await database.Source.OpenConnectionAsync();
        return await ShiftBook.TotalsAsync(db, Cashier.OrgId, (await ShiftAsync())!, default);
    }

    /// <summary>A drawer holding this much, counted in ten-pesewa coins.</summary>
    public static DrawerTally Counted(long cash) => new(new Dictionary<string, int> { ["1000"] = (int)(cash / 1_000) }, 0, 0);

    public async Task ScanAsync(params string[] codes)
    {
        foreach (var code in codes)
            await Checkout.AddAsync(Cashier, code, default);
    }

    public async Task<Guid?> PayAsync(params Payment[] payments)
    {
        var open = await ReadAsync();
        return await Charges.ChargeAsync(Cashier, open.Basket.Id, open.Basket.Revision, payments, default);
    }

    /// <summary>A verified customer with a limit, their own deposit and points.</summary>
    public async Task<Guid> CustomerAsync(long limit = 0, int points = 0)
    {
        var context = new CommandContext(Cashier.OrgId, "test") { ActorId = Cashier.UserId };
        var id = await new CustomerCommands(commands).CreateAsync(
            context,
            Guid.CreateVersion7(),
            new CustomerFields("Kojo Asante", "024 123 4567", CustomerKinds.Individual, null, null),
            default
        );
        await database.RunAsync($"UPDATE customer SET credit_limit = {limit}, kyc_verified_at = now() WHERE id = '{id}'");
        await database.RunAsync("UPDATE org SET loyalty_enabled = true, loyalty_point_value = 100");
        if (points > 0)
            await database.RunAsync(
                $"""
                INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, point_value, occurred_at)
                VALUES (uuidv7(), '{Cashier.OrgId}', '{id}', 'earn', {points}, 100, now())
                """
            );
        await People.AttachAsync(Cashier, id, default);
        return id;
    }

    public static async Task RefusedAsync(string code, Func<Task> act) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RuleException>(act)).Code);
}
