using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Returns;

/// <summary>A sale made on this till, as the cashier picks it from a list.</summary>
/// <param name="Problem">Why the server refused one of its refunds, which somebody has to look at.</param>
public sealed record PastSale(
    Guid Id,
    string? Receipt,
    DateTimeOffset At,
    long Total,
    string? Customer,
    int Lines,
    bool Returned,
    string? Problem
);

/// <summary>Reads the sales this till made, with what its own refunds already gave back.</summary>
internal static class PastSales
{
    private const int MostRows = 50;

    /// <summary>The newest first; with something typed, only those whose number or customer contains it.</summary>
    public static List<PastSale> List(SqliteConnection db, RegisterFile register, string typed)
    {
        var text = typed.Trim();
        return db.Query(
            $"""
            SELECT l.id, json_extract(l.payload, '$.receiptNumber'), json_extract(l.payload, '$.deviceTime'),
              json_extract(l.payload, '$.clockOffsetMs'), json_extract(l.payload, '$.total'),
              coalesce(json_extract(l.payload, '$.customer.businessName'), json_extract(l.payload, '$.customer.name')),
              json_array_length(l.payload, '$.lines'),
              EXISTS (SELECT 1 FROM refund r WHERE r.org_id = l.org_id AND r.original_sale_id = l.id),
              (SELECT r.blocked_reason FROM refund r WHERE r.org_id = l.org_id AND r.original_sale_id = l.id
                AND r.blocked_reason IS NOT NULL LIMIT 1)
            FROM local_sale l WHERE l.org_id = {register.OrgId} AND l.device_id = {register.DeviceId}
              AND ({text} = '' OR instr(lower(json_extract(l.payload, '$.receiptNumber')), lower({text})) > 0
                OR instr(lower(coalesce(json_extract(l.payload, '$.customer.businessName'), '')), lower({text})) > 0
                OR instr(lower(coalesce(json_extract(l.payload, '$.customer.name'), '')), lower({text})) > 0)
            ORDER BY l.id DESC LIMIT {MostRows}
            """,
            r => new PastSale(
                r.Id(0),
                r.Text(1),
                r.Time(2).AddMilliseconds(-r.GetInt64(3)),
                r.GetInt64(4),
                r.Text(5),
                r.GetInt32(6),
                r.GetBoolean(7),
                r.Text(8)
            )
        );
    }

    public static Guid? ByReceipt(SqliteConnection db, RegisterFile register, string receipt) =>
        db.First(
            $"""
            SELECT id FROM local_sale WHERE org_id = {register.OrgId} AND json_extract(payload, '$.receiptNumber') = {receipt}
              AND device_id = {register.DeviceId}
            """,
            r => (Guid?)r.Id(0)
        );

    /// <summary>Whether the server has the sale and everything this till gave back of it.</summary>
    public static bool Sent(SqliteConnection db, RegisterFile register, Guid saleId) =>
        db.First(
            $"""
            SELECT store_sequence IS NOT NULL AND NOT EXISTS (SELECT 1 FROM refund r WHERE r.org_id = l.org_id
              AND r.original_sale_id = l.id AND r.accepted_at IS NULL)
            FROM local_sale l WHERE org_id = {register.OrgId} AND id = {saleId}
            """,
            r => r.GetBoolean(0)
        );

    public static SoldSale? One(SqliteConnection db, RegisterFile register, LocalCatalogue catalogue, Guid saleId)
    {
        var (sale, receipt) = db.First(
            $"""
            SELECT payload, receipt FROM local_sale
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND id = {saleId}
            """,
            r => (SaleEvents.Stored(r.GetString(0)), r.Text(1) is { } text ? StoredReceipts.Read(text) : null)
        );
        if (sale is null)
            return null;
        var refunds = RefundsOf(db, register, saleId);
        var cash = refunds.Where(r => r.Tender.Kind == TenderKinds.Cash).Select(r => Money.Subtract(r.Total, r.CashRounding));
        var products = catalogue.References(db).Products;
        return new SoldSale(
            sale,
            sale.At,
            receipt,
            refunds
                .SelectMany(r => r.Lines)
                .GroupBy(l => l.OriginalLineId)
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Tax.QuantityThousandths)),
            Money.Sum(cash),
            Money.Sum(refunds.Select(r => r.AccountCredit)),
            refunds.Sum(r => r.PointsReturned),
            sale.Lines.Select(l => l.ProductId)
                .Distinct()
                .ToDictionary(id => id, id => products.GetValueOrDefault(id)?.FinalSale ?? false),
            Money.Sum(refunds.Where(r => r.Tender.Kind == TenderKinds.Momo).Select(r => r.Total))
        );
    }

    public static List<RefundSnapshot> RefundsOf(SqliteConnection db, RegisterFile register, Guid saleId) =>
        db.Query($"SELECT payload FROM refund WHERE org_id = {register.OrgId} AND original_sale_id = {saleId} ORDER BY id", r =>
        {
            using var stored = JsonDocument.Parse(r.GetString(0));
            return RefundEvents.Decode(stored.RootElement).Refund;
        });

    /// <summary>The receipt of one refund, or of the sale itself.</summary>
    public static ReceiptDocument? Receipt(SqliteConnection db, RegisterFile register, Guid id) =>
        db.First(
            $"""
            SELECT receipt FROM local_sale WHERE org_id = {register.OrgId} AND id = {id}
            UNION ALL SELECT receipt FROM refund WHERE org_id = {register.OrgId} AND id = {id}
            """,
            r => r.Text(0) is { } text ? StoredReceipts.Read(text) : null
        );
}
