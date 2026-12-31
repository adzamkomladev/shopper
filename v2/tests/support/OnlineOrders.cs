using Shopper.Application.Orders;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>Placed online orders in the demo shop, written as checkout leaves them: priced, unpaid, nothing held yet.</summary>
public sealed class OnlineOrders(Database database, Shop shop, CommandContext context)
{
    public const string Water = "VOLTIC-500";
    public const string Coke = "COKE-500";

    public Shop Shop => shop;
    public CommandContext Context => context;
    public OrderHolds Holds => new(shop.Commands, database.Source);

    public static async Task<OnlineOrders> OpenAsync(Database database)
    {
        var (shop, register) = await DemoRegister.CreateAsync(database);
        return new OnlineOrders(database, shop, new CommandContext(register.Scope.OrgId, "test"));
    }

    public Task StockAsync(string sku, int thousandths, string branch = "Makola Junction") =>
        database.RunAsync(
            $"""
            INSERT INTO stock_movement (org_id, branch_id, product_id, reason, quantity_thousandths)
            SELECT p.org_id, b.id, p.id, 'adjustment', {thousandths} FROM product p JOIN branch b ON b.org_id = p.org_id
            WHERE p.sku = '{sku}' AND b.name = '{branch}' ORDER BY b.id LIMIT 1
            """
        );

    public async Task<Guid> PlaceAsync(TimeSpan holdFor, params (string Sku, int Thousandths)[] lines)
    {
        var id = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO online_order (id, org_id, store_id, branch_id, inbox_cursor, fulfilment, slot_start, slot_end,
              customer_name, customer_phone, base, vat, nhil, getfund, covid, gross, hold_expires_at)
            SELECT '{id}', org_id, store_id, id, (SELECT count(*) + 1 FROM online_order), 'pickup', now() + interval '2 hours',
              now() + interval '3 hours', 'Esi', '0241234567', 0, 0, 0, 0, 0, 0,
              now() + interval '{(long)holdFor.TotalMilliseconds} milliseconds'
            FROM branch ORDER BY id LIMIT 1
            """
        );
        for (var i = 0; i < lines.Length; i++)
            await AddLineAsync(id, i + 1, lines[i].Sku, lines[i].Thousandths);
        return id;
    }

    public Task AddLineAsync(Guid order, int position, string sku, int thousandths) =>
        database.RunAsync(
            $"""
            INSERT INTO online_order_line (org_id, order_id, position, kind, product_id, price_id, quantity_thousandths, gross, payload)
            SELECT p.org_id, '{order}', {position}, 'product', p.id, c.id, {thousandths}, c.amount * {thousandths} / 1000, '{"{}"}'
            FROM product p JOIN price c ON c.org_id = p.org_id AND c.product_id = p.id WHERE p.sku = '{sku}' LIMIT 1
            """
        );

    public Task<string> StatusAsync(Guid order) => database.OneAsync($"SELECT status FROM online_order WHERE id = '{order}'");

    /// <summary>What the order holds or held: product, quantity, and why it was given back.</summary>
    public Task<List<string>> HeldAsync(Guid order) =>
        database.RowsAsync(
            $"""
            SELECT concat_ws('|', p.sku, h.quantity_thousandths, h.release_reason) FROM stock_hold h
            JOIN product p ON p.id = h.product_id WHERE h.order_id = '{order}' ORDER BY p.sku
            """
        );

    public Task<string> AuditsAsync(string command) =>
        database.OneAsync($"SELECT count(*) FROM audit_log WHERE command = '{command}'");
}
