using System.Text.Json;
using Npgsql;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Refunds;

/// <summary>Finds a sale made on any of the store's registers, with what its refunds already gave back.</summary>
public static class RefundLookup
{
    public static async Task<SoldSale?> ByReceiptAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid storeId,
        string receiptNumber,
        CancellationToken ct
    )
    {
        var id = await db.FirstAsync(
            $"SELECT id FROM sale WHERE org_id = {orgId} AND store_id = {storeId} AND receipt_number = {receiptNumber}",
            r => (Guid?)r.GetGuid(0),
            ct
        );
        return id is { } found ? await ByIdAsync(db, orgId, storeId, found, ct) : null;
    }

    public static async Task<SoldSale?> ByIdAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid storeId,
        Guid saleId,
        CancellationToken ct
    )
    {
        var found = await db.FirstAsync(
            $"""
            SELECT s.payload::text, s.occurred_at, s.receipt::text,
              coalesce(sum(r.total - r.cash_rounding) FILTER (WHERE r.tender_kind = 'cash'), 0)::bigint,
              coalesce(sum(r.account_credit), 0)::bigint, coalesce(sum(r.points_returned), 0)::int,
              coalesce(sum(r.total) FILTER (WHERE r.tender_kind = 'momo'), 0)::bigint
            FROM sale s LEFT JOIN refund r ON r.org_id = s.org_id AND r.original_sale_id = s.id
            WHERE s.org_id = {orgId} AND s.id = {saleId} AND s.store_id = {storeId} GROUP BY s.org_id, s.id
            """,
            r => new
            {
                Sale = SaleEvents.Stored(r.GetString(0)),
                At = r.Time(1),
                Receipt = r.Text(2) is { } text ? StoredReceipts.Read(text) : null,
                Cash = r.GetInt64(3),
                Account = r.GetInt64(4),
                Points = r.GetInt32(5),
                Momo = r.GetInt64(6),
            },
            ct
        );
        if (found is null)
            return null;
        var products = found.Sale.Lines.Select(l => l.ProductId).Distinct().ToArray();
        var flags = await db.QueryAsync(
            $"SELECT id, final_sale FROM product WHERE org_id = {orgId} AND id = ANY({products})",
            r => (Id: r.GetGuid(0), Final: r.GetBoolean(1)),
            ct
        );
        return new SoldSale(
            found.Sale,
            found.At,
            found.Receipt,
            await ReturnedAsync(db, orgId, saleId, ct),
            found.Cash,
            found.Account,
            found.Points,
            flags.ToDictionary(f => f.Id, f => f.Final),
            found.Momo
        );
    }

    private static async Task<Dictionary<Guid, long>> ReturnedAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid saleId,
        CancellationToken ct
    )
    {
        var rows = await db.QueryAsync(
            $"""
            SELECT l.original_line_id, sum(l.quantity_thousandths)::bigint FROM refund_line l
            JOIN refund r ON r.org_id = l.org_id AND r.id = l.refund_id
            WHERE l.org_id = {orgId} AND r.original_sale_id = {saleId} GROUP BY l.original_line_id
            """,
            r => (Line: r.GetGuid(0), Quantity: r.GetInt64(1)),
            ct
        );
        return rows.ToDictionary(r => r.Line, r => r.Quantity);
    }
}
