using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Registers;
using Shopper.Application.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>T03: who may do what, on which register, at what time.</summary>
public sealed class AuthorityTests
{
    private static readonly Guid Org = Golden.Id("orgId");
    private static readonly Guid Cashier = Golden.Id("cashierId");

    public static TheoryData<string, string> Refusals =>
        new()
        {
            { "UPDATE device_credential SET revoked_at = now()", "INVALID_SESSION" },
            { "UPDATE cashier_session SET revoked_at = now()", "INVALID_SESSION" },
            { "UPDATE cashier_session SET expires_at = '2026-10-15T11:59:59Z'", "INVALID_SESSION" },
            { "UPDATE cashier_session SET permissions = permissions - 'sale.create'", "INVALID_SESSION" },
            { "UPDATE cashier_session SET token_hash = 'another proof'", "INVALID_SESSION" },
        };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_sale_without_live_authority_is_refused(string change, string code)
    {
        await using var database = await Database.BeforeTradingAsync();
        await database.RunAsync(change);
        var refused = await Assert.ThrowsAsync<RuleException>(() => new Shop(database).AcceptAsync(Golden.Sales[0]));
        Assert.Equal((code, "0"), (refused.Code, await database.OneAsync("SELECT count(*) FROM sale")));
    }

    [Fact]
    public async Task A_register_cannot_sell_for_another_branch_store_or_shop()
    {
        await using var database = await Database.BeforeTradingAsync();
        var sale = SaleEvents.Decode(Golden.Sales[0].Event);
        foreach (
            var elsewhere in new[]
            {
                sale.Sale with
                {
                    OrgId = Guid.NewGuid(),
                },
                sale.Sale with
                {
                    StoreId = Guid.NewGuid(),
                },
                sale.Sale with
                {
                    BranchId = Guid.NewGuid(),
                },
                sale.Sale with
                {
                    DeviceId = Guid.NewGuid(),
                },
            }
        )
            Assert.Equal(
                "SCOPE",
                (
                    await Assert.ThrowsAsync<RuleException>(() => new Shop(database).AcceptAsync(sale with { Sale = elsewhere }))
                ).Code
            );
    }

    /// <summary>A discount needs the permission when it was given and still now; plain sales by the same person go through.</summary>
    [Fact]
    public async Task Losing_a_permission_stops_what_needed_it_and_nothing_else()
    {
        await using var database = await Database.BeforeTradingAsync();
        await database.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code IN ('sale.discount', 'sale.price_override'))"
        );
        var shop = new Shop(database);
        await shop.AcceptAsync(Golden.Sales.Single(s => s.Name == "cash with change"));
        var discounted = Golden.Sales.Single(s => s.Name == "line discount");
        Assert.Equal("INVALID_SESSION", (await Assert.ThrowsAsync<RuleException>(() => shop.AcceptAsync(discounted))).Code);
    }

    /// <summary>A cashier's price change stands only when a manager who may approve it is named.</summary>
    [Fact]
    public async Task A_price_override_needs_a_manager_who_may_approve_it()
    {
        await using var database = await Database.BeforeTradingAsync();
        var shop = new Shop(database);
        var sold = SaleEvents.Decode(Golden.Sales.Single(s => s.Name == "cash with change").Event);
        var line = sold.Sale.Lines[0];
        SaleEvent Overridden(Guid? approver)
        {
            var tax = line.Tax;
            var input = new TaxInput(
                tax.Rule,
                tax.On,
                tax.TaxClass,
                tax.PriceMode,
                tax.Registered,
                60_000,
                tax.QuantityThousandths
            );
            var cheaper = line with { Tax = Tax.Line(input), Override = new PriceOverride(120_000, "Dented tin", approver) };
            var totals = SaleTotals.Of([cheaper.Tax]);
            return sold with { Sale = sold.Sale with { Lines = [cheaper], Totals = totals, Total = 60_000, Change = 140_000 } };
        }
        await database.RunAsync("UPDATE cashier_session SET permissions = permissions - 'sale.price_override'");

        Assert.Equal("INVALID_SESSION", (await Assert.ThrowsAsync<RuleException>(() => shop.AcceptAsync(Overridden(null)))).Code);
        Assert.Equal(
            "INVALID_SESSION",
            (await Assert.ThrowsAsync<RuleException>(() => shop.AcceptAsync(Overridden(Guid.NewGuid())))).Code
        );
        await shop.AcceptAsync(Overridden(Cashier));
        Assert.Equal(
            Cashier.ToString(),
            await database.OneAsync(
                "SELECT approver_id FROM audit_log WHERE command = 'sale.accept' ORDER BY chain_seq DESC LIMIT 1"
            )
        );
    }

    [Fact]
    public async Task Five_wrong_pins_lock_that_pin_even_for_the_right_one()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var efua = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE name = 'Efua Mensah'"));
        var login = new CashierLogin(shop.Commands, database.Source);
        Task<(LoginResponse? Session, SignInRefusal? Refused)> Try(string pin) =>
            login.SignInAsync(
                register.Scope,
                new LoginRequest(register.Scope.DeviceId, register.Token, efua, pin),
                "test",
                default
            );

        Assert.NotNull((await Try("1234")).Session);
        for (var i = 1; i <= 5; i++)
            Assert.Equal(i < 5 ? 401 : 429, (await Try("0000")).Refused!.Status);
        var locked = await Try("1234");
        Assert.Null(locked.Session);
        Assert.InRange(
            locked.Refused!.LockedUntil!.Value,
            DateTimeOffset.UtcNow.AddMinutes(14),
            DateTimeOffset.UtcNow.AddMinutes(16)
        );
        // Someone else at the same counter is not locked out.
        var yaw = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE name = 'Yaw Boateng'"));
        var other = await login.SignInAsync(
            register.Scope,
            new LoginRequest(register.Scope.DeviceId, register.Token, yaw, "1357"),
            "test",
            default
        );
        Assert.NotNull(other.Session);
    }

    [Fact]
    public async Task A_cashier_cannot_change_a_price_and_a_manager_can()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        async Task<SetPriceResponse> Change(string name, string pin)
        {
            var session = await register.SignInAsync(shop, database, name, pin);
            var context = await RegisterSessions.RequireAsync(
                database.Source,
                register.Scope,
                session.Token,
                Permissions.WriteProducts,
                "test",
                default
            );
            return await new Prices(shop.Commands).SetAsync(
                context,
                product,
                new SetPriceRequest(720_000, "New delivery"),
                default
            );
        }

        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<RuleException>(() => Change("Efua Mensah", "1234"))).Code);
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id = '{product}'"));

        var changed = await Change("Yaw Boateng", "1357");
        Assert.Equal((689_000L, 720_000L), (changed.PreviousAmount!.Value, changed.Price.Amount));
        Assert.Equal(
            "Yaw Boateng|New delivery|689000|720000",
            await database.OneAsync(
                """
                SELECT concat_ws('|', u.name, a.reason, a.before->>'amount', a.after->>'amount') FROM audit_log a
                JOIN "user" u ON u.id = a.actor_id WHERE a.command = 'price.set'
                """
            )
        );
    }

    [Fact]
    public async Task Another_shop_cannot_find_or_reprice_this_shops_products()
    {
        await using var database = await Database.CreateAsync();
        var stranger = Guid.Parse(await database.OneAsync($"SELECT id FROM org WHERE id <> '{Org}' LIMIT 1"));
        var prices = await database.OneAsync("SELECT count(*) FROM price");
        var product = Golden.References.Products.Keys.First();
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            new Prices(new Shop(database).Commands).SetAsync(
                new CommandContext(stranger, "test"),
                product,
                new SetPriceRequest(10_000, "Not mine"),
                default
            )
        );
        Assert.Equal("PRODUCT_UNKNOWN", refused.Code);
        await using var db = await database.Source.OpenConnectionAsync();
        Assert.DoesNotContain(await ProductList.SearchAsync(db, stranger, null, null, 500, default), p => p.Id == product);
        Assert.Equal(prices, await database.OneAsync("SELECT count(*) FROM price"));
    }
}
