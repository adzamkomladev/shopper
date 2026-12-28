using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>T03 for prices: who may change one, and whose it is.</summary>
public sealed class PriceTests
{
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
        var stranger = Guid.Parse(await database.OneAsync($"SELECT id FROM org WHERE id <> '{Golden.Id("orgId")}' LIMIT 1"));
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
