using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Orders;

public sealed record OrderViewLine(string Name, string Unit, long Quantity, long Gross);

public sealed record OrderMoment(string Status, DateTimeOffset At);

/// <summary>An order as its shopper sees it: nothing about staff, accounts, prices' records or the shop's own ids.</summary>
/// <param name="Tax">VAT and levies already inside the total.</param>
public sealed record OrderView(
    long Number,
    string Status,
    string Branch,
    string Fulfilment,
    DateTimeOffset SlotStart,
    DateTimeOffset SlotEnd,
    DeliveryAddress? Address,
    string Name,
    DateTimeOffset HeldUntil,
    DateTimeOffset PlacedAt,
    string? ReceiptNumber,
    long Tax,
    long Total,
    IReadOnlyList<OrderViewLine> Lines,
    IReadOnlyList<OrderMoment> Timeline,
    bool Reviewed,
    bool Reviewable
)
{
    internal static async Task<OrderView?> ReadAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid id,
        string? digest,
        CancellationToken ct
    )
    {
        // The hold is over the moment its time passes, whenever its workflow gets to say so.
        var result = await db.FirstAsync(
            $"""
            SELECT o.inbox_cursor, CASE WHEN o.status = 'placed' AND o.hold_expires_at <= now() THEN 'expired' ELSE o.status END,
              b.name, o.fulfilment, o.slot_start, o.slot_end, o.delivery_address::text, o.customer_name, o.hold_expires_at,
              o.placed_at, o.receipt_number, o.vat + o.nhil + o.getfund + o.covid, o.gross,
              EXISTS(SELECT FROM order_review r WHERE r.org_id=o.org_id AND r.order_id=o.id),
              coalesce(o.status='completed' AND o.completed_at BETWEEN now()-interval '9 days' AND now(),false),
              EXISTS(SELECT FROM online_order_adjustment a WHERE a.org_id=o.org_id AND a.order_id=o.id)
            FROM online_order o JOIN branch b ON b.org_id = o.org_id AND b.id = o.branch_id
            WHERE o.org_id = {orgId} AND o.id = {id} AND (o.view_token_digest = {digest} OR ({digest}::text IS NULL AND o.status='completed'))
            """,
            r => new
            {
                Adjusted = r.GetBoolean(15),
                Order = new OrderView(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.Time(4),
                    r.Time(5),
                    r.Text(6) is { } address ? DeliveryAddress.From(JsonNode.Parse(address)!) : null,
                    r.GetString(7),
                    r.Time(8),
                    r.Time(9),
                    r.Text(10),
                    r.GetInt64(11),
                    r.GetInt64(12),
                    [],
                    [],
                    r.GetBoolean(13),
                    r.GetBoolean(14) && !r.GetBoolean(13)
                ),
            },
            ct
        );
        if (result is null)
            return null;
        var order = result.Order;
        if (result.Adjusted)
        {
            var sold = (await OrderGoods.ReadAsync(db, orgId, id, ct)).Sold;
            var totals = SaleTotals.Of(sold.Select(i => i.Tax));
            order = order with
            {
                Total = totals.Gross,
                Tax = totals.Levies,
                Lines = [.. sold.Select(i => new OrderViewLine(i.Name, i.Unit, i.Tax.QuantityThousandths, i.Tax.Gross))],
            };
        }
        var lines = result.Adjusted
            ? order.Lines
            : await db.QueryAsync(
                $"""
                SELECT payload->>'name', coalesce(payload->>'baseUnit', 'each'), quantity_thousandths::bigint, gross
                FROM online_order_line WHERE org_id = {orgId} AND order_id = {id} ORDER BY position
                """,
                r => new OrderViewLine(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)),
                ct
            );
        return order with
        {
            Lines = lines,
            Timeline = await db.QueryAsync(
                $"SELECT status, at FROM online_order_event WHERE org_id = {orgId} AND order_id = {id} ORDER BY at, id",
                r => new OrderMoment(r.GetString(0), r.Time(1)),
                ct
            ),
        };
    }
}
