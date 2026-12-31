using Shopper.Application.Catalogue;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class PriceDraftTests
{
    [Fact]
    public async Task A_stale_price_draft_is_refused_and_old_clients_can_still_write()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        var version = await database.OneAsync($"SELECT id FROM price WHERE product_id='{product}'");
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        var prices = new Prices(shop.Commands);
        await prices.SetAsync(context, product, new SetPriceRequest(700_000, "First edit", ExpectedVersion: version), default);
        var refusal = await Assert.ThrowsAsync<RuleException>(() =>
            prices.SetAsync(context, product, new SetPriceRequest(710_000, "Stale edit", ExpectedVersion: version), default)
        );
        Assert.Equal("CONFLICT", refusal.Code);
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
        await prices.SetAsync(context, product, new SetPriceRequest(720_000, "Older client"), default);
        Assert.Equal("3", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
    }

    [Fact]
    public async Task A_branch_scoped_manager_cannot_set_a_shopwide_price()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        await database.RunAsync(
            $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT org_id,id,'{register.Scope.BranchId}' FROM member WHERE user_id='{session.UserId}'"
        );
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        var prices = new Prices(shop.Commands);
        var refusal = await Assert.ThrowsAsync<RuleException>(() =>
            prices.SetAsync(context, product, new SetPriceRequest(700_000, "Across shop"), default)
        );
        Assert.Equal("FORBIDDEN", refusal.Code);
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
        await prices.SetAsync(context, product, new SetPriceRequest(710_000, "This branch", ThisBranchOnly: true), default);
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM price WHERE product_id='{product}' AND branch_id='{register.Scope.BranchId}'"
            )
        );
    }

    [Fact]
    public async Task Empty_version_means_a_product_must_still_have_no_price()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var product = Guid.CreateVersion7();
        await database.RunAsync(
            $"INSERT INTO product(id,org_id,sku,name,base_unit,tax_class_id) SELECT '{product}',org_id,'DAY4-NEW','New','each',id FROM tax_class WHERE org_id='{register.Scope.OrgId}' AND code='standard'"
        );
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        var prices = new Prices(shop.Commands);
        await prices.SetAsync(context, product, new SetPriceRequest(100_000, "First price", ExpectedVersion: ""), default);
        var refusal = await Assert.ThrowsAsync<RuleException>(() =>
            prices.SetAsync(context, product, new SetPriceRequest(110_000, "Another first price", ExpectedVersion: ""), default)
        );
        Assert.Equal("CONFLICT", refusal.Code);
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
    }

    [Fact]
    public async Task Competing_future_prices_for_the_same_start_cannot_replace_the_first_draft()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        var version = await database.OneAsync($"SELECT id FROM price WHERE product_id='{product}'");
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        var when = DateTimeOffset.UtcNow.AddDays(1);
        var prices = new Prices(shop.Commands);
        await prices.SetAsync(
            context,
            product,
            new SetPriceRequest(700_000, "First scheduled", ValidFrom: when, ExpectedVersion: version),
            default
        );
        var refusal = await Assert.ThrowsAsync<RuleException>(() =>
            prices.SetAsync(
                context,
                product,
                new SetPriceRequest(710_000, "Conflicting schedule", ValidFrom: when, ExpectedVersion: version),
                default
            )
        );
        Assert.Equal("CONFLICT", refusal.Code);
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
    }
}
