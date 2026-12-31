using Shopper.Application.Orders;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>A guest's order: priced by the server, holding real stock, and readable only with its own key.</summary>
public sealed class StorefrontOrderTests
{
    private const string Water = "VOLTIC-500";
    private const string Milo = "MILO-400";

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<RuleException>(act)).Code;

    [Fact]
    public async Task The_same_checkout_sent_twice_places_one_order_that_holds_its_stock()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var basket = await shop.BasketAsync((Water, 2_000), (Milo, 1_000));
        var request = await shop.RequestAsync(basket);

        var both = await Task.WhenAll(
            shop.Orders.PlaceAsync(shop.Context, shop.Branch, basket, request, default),
            shop.Orders.PlaceAsync(shop.Context, shop.Branch, basket, request, default)
        );

        Assert.Equal(both[0], both[1]);
        Assert.Equal(
            ["749000|0241234567|placed|749000"],
            await database.RowsAsync(
                """
                SELECT concat_ws('|', o.gross, o.customer_phone, o.status, o.base + o.vat + o.nhil + o.getfund + o.covid
                  + (SELECT sum((payload->'tax'->>'roundingAdjustment')::bigint) FROM online_order_line)) FROM online_order o
                """
            )
        );
        Assert.Equal(
            "3000",
            await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_hold WHERE released_at IS NULL")
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'order.place'"));
        Assert.Single(shop.Shop.Outbox.Jobs.OfType<OrderMoved>());
    }

    [Fact]
    public async Task Two_shoppers_cannot_both_buy_the_last_one()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        await shop.LeaveAsync(Milo, 1_000);
        var (first, second) = (await shop.BasketAsync((Milo, 1_000)), await shop.BasketAsync((Milo, 1_000)));
        var late = await shop.RequestAsync(second);

        var order = await shop.PlaceAsync(first);
        Assert.Equal(
            "STOCK_SHORT",
            await RefusedAsync(() => shop.Orders.PlaceAsync(shop.Context, shop.Branch, second, late, default))
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM online_order"));

        await new OrderHolds(shop.Shop.Commands, database.Source).CancelAsync(shop.Context, order, default);
        await shop.Orders.PlaceAsync(shop.Context, shop.Branch, second, late, default);
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM online_order"));
    }

    [Fact]
    public async Task A_total_or_basket_the_shopper_did_not_see_is_never_ordered()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var basket = await shop.BasketAsync((Milo, 1_000));
        var request = await shop.RequestAsync(basket);
        Task Place(ShopBasket from, OrderRequest asked) =>
            shop.Orders.PlaceAsync(shop.Context, shop.Branch, from, asked, default);

        Assert.Equal("BASKET_CHANGED", await RefusedAsync(() => Place(basket with { Key = Guid.NewGuid() }, request)));
        await database.RunAsync(
            $"""
            INSERT INTO price (org_id, product_id, branch_id, amount, valid_from)
            SELECT org_id, product_id, '{shop.Branch}', amount + 10000, valid_from FROM price
            """
        );
        Assert.Equal("PRICE_CHANGED", await RefusedAsync(() => Place(basket, request)));
        await database.RunAsync("UPDATE product SET online_visible = false");
        Assert.Equal("STOCK_SHORT", await RefusedAsync(() => Place(basket, request)));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM online_order"));
    }

    [Fact]
    public async Task A_slot_takes_no_more_orders_than_its_places_and_only_times_the_branch_offers()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        await database.RunAsync("UPDATE branch_fulfilment SET slot_capacity = 1, delivery = false");
        await shop.PlaceAsync(await shop.BasketAsync((Water, 1_000)));
        var basket = await shop.BasketAsync((Water, 1_000));
        var request = await shop.RequestAsync(basket);
        Task Place(OrderRequest asked) => shop.Orders.PlaceAsync(shop.Context, shop.Branch, basket, asked, default);

        Assert.Equal("SLOT_GONE", await RefusedAsync(() => Place(request)));
        Assert.Equal("SLOT_GONE", await RefusedAsync(() => Place(request with { Slot = request.Slot.AddMinutes(7) })));
        var delivered = request with { Fulfilment = "delivery", Address = new("12 Oxford Street", "Osu", "Accra", null) };
        Assert.Equal("CLOSED", await RefusedAsync(() => Place(delivered)));
        Assert.Equal("CONTACT", await RefusedAsync(() => Place(request with { Phone = "12345" })));
    }

    [Fact]
    public async Task Delivery_adds_the_branch_fee_and_needs_an_address()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var basket = await shop.BasketAsync((Milo, 1_000));
        var request = await shop.RequestAsync(basket, "delivery");

        Assert.Equal(
            "ADDRESS",
            await RefusedAsync(() =>
                shop.Orders.PlaceAsync(shop.Context, shop.Branch, basket, request with { Address = null }, default)
            )
        );
        var order = (await shop.ViewAsync(await shop.PlaceAsync(basket, "delivery"), basket.Key))!;

        Assert.Equal(["Milo tin 400 g", "Delivery"], order.Lines.Select(l => l.Name));
        Assert.Equal(order.Lines.Sum(l => l.Gross), order.Total);
        Assert.Equal("Osu", order.Address!.Area);
    }

    [Fact]
    public async Task An_order_is_shown_only_to_whoever_holds_its_key()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var (mine, theirs) = (await shop.BasketAsync((Milo, 1_000)), await shop.BasketAsync((Water, 1_000)));
        var order = await shop.PlaceAsync(mine);
        await shop.PlaceAsync(theirs);

        Assert.Equal("Esi Nyarko", (await shop.ViewAsync(order, mine.Key))!.Name);
        Assert.Null(await shop.ViewAsync(order, theirs.Key));
        Assert.Null(await shop.ViewAsync(order, Guid.Empty));
        await database.RunAsync("UPDATE online_order SET hold_expires_at = now() - interval '1 second'");
        Assert.Equal("expired", (await shop.ViewAsync(order, mine.Key))!.Status);
    }

    [Fact]
    public async Task The_store_lists_only_what_is_visible_priced_and_in_stock_at_the_branch()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        async Task<int> Found(string search) =>
            (
                await shop.ReadAsync(db =>
                    Storefront.ListAsync(db, shop.Context.OrgId, shop.Branch, new StoreQuery(search, null, 1), default)
                )
            ).Total;

        Assert.Equal(1, await Found("milo"));
        Assert.Equal(0, await Found("%"));
        await shop.PlaceAsync(await shop.BasketAsync((Water, 1_000)));
        await shop.LeaveAsync(Water, 1_000);
        Assert.Equal(1, await Found("voltic"));
        await database.RunAsync("UPDATE product SET online_visible = false WHERE sku = 'MILO-400'");
        Assert.Equal(0, await Found("milo"));
    }
}
