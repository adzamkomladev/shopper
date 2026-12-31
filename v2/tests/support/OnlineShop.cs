using Npgsql;
using Shopper.Application.Orders;
using Shopper.Application.Setup;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>The demo shop with its online store open, and a shopper who fills a basket and checks out.</summary>
public sealed class OnlineShop(Database database, Shop shop, CommandContext context, Guid branch)
{
    public Shop Shop => shop;
    public CommandContext Context => context;
    public Guid Branch => branch;
    public StorefrontOrders Orders => new(shop.Commands);

    public static async Task<OnlineShop> OpenAsync(Database database)
    {
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var context = new CommandContext(register.Scope.OrgId, "test");
        await new DemoStorefront(shop.Commands).OpenAsync(context, default);
        // Never closed, so a test may run at any hour.
        await database.RunAsync("UPDATE branch_fulfilment SET opens = '00:00', closes = '23:59', lead_minutes = 0");
        return new OnlineShop(database, shop, context, register.Scope.BranchId);
    }

    public async Task<Guid> ProductAsync(string sku) =>
        Guid.Parse(await database.OneAsync($"SELECT id FROM product WHERE sku = '{sku}'"));

    /// <summary>Leaves exactly this much of a product on the shelf.</summary>
    public Task LeaveAsync(string sku, int thousandths) =>
        database.RunAsync(
            $"UPDATE stock_movement SET quantity_thousandths = {thousandths} WHERE product_id = (SELECT id FROM product WHERE sku = '{sku}')"
        );

    public async Task<ShopBasket> BasketAsync(params (string Sku, long Quantity)[] items)
    {
        var lines = new List<BasketItem>();
        foreach (var (sku, quantity) in items)
            lines.Add(new BasketItem(await ProductAsync(sku), quantity));
        return new ShopBasket(branch, Guid.NewGuid(), lines);
    }

    public async Task<T> ReadAsync<T>(Func<NpgsqlConnection, Task<T>> read)
    {
        await using var db = await database.Source.OpenConnectionAsync();
        return await read(db);
    }

    public async Task<DateTimeOffset> SlotAsync(int index = 0) =>
        (await ReadAsync(db => StorefrontSlots.ReadAsync(db, context.OrgId, branch, DateTimeOffset.UtcNow, default)))
            .Slots[index]
            .Start;

    /// <summary>What the checkout page would send for this basket.</summary>
    public async Task<OrderRequest> RequestAsync(ShopBasket basket, string fulfilment = "pickup")
    {
        var quote = await ReadAsync(db =>
            StorefrontQuote.ReadAsync(db, context.OrgId, branch, basket.Items, DateTimeOffset.UtcNow, default)
        );
        var delivery = fulfilment == "delivery";
        return new OrderRequest(
            basket.Key,
            delivery ? quote.DeliveredTotal : quote.Total,
            fulfilment,
            // Far enough ahead that a test cannot cross it.
            await SlotAsync(2),
            "Esi Nyarko",
            "+233 24 123 4567",
            "",
            delivery ? new DeliveryAddress("12 Oxford Street", "Osu", "Accra", null) : null
        );
    }

    public async Task<Guid> PlaceAsync(ShopBasket basket, string fulfilment = "pickup") =>
        await Orders.PlaceAsync(context, branch, basket, await RequestAsync(basket, fulfilment), default);

    public Task<OrderView?> ViewAsync(Guid order, Guid key) =>
        ReadAsync(db => StorefrontOrders.ReadAsync(db, context.OrgId, order, key, default));
}
