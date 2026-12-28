using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>A basket as it is stored. Prices are not: they are worked out again each time it is shown.</summary>
internal sealed record StoredBasket(
    Guid Id,
    int Revision,
    Guid? CustomerId,
    IReadOnlyList<DraftLine> Lines,
    IReadOnlyList<BasketPayment> Payments
)
{
    public List<SaleTender> Tenders => [.. Payments.Where(p => p.Counts).Select(p => p.Tender)];

    public bool Waiting => Payments.Any(p => p.Waiting);
}

/// <summary>Reads and writes v1's basket tables, one open basket for each cashier.</summary>
internal static class BasketRows
{
    public static StoredBasket? Open(SqliteConnection db, RegisterFile register, Guid cashierId)
    {
        var found = db.First(
            $"""
            SELECT id, revision, customer_id FROM sale_draft WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
              AND branch_id = {register.BranchId} AND cashier_id = {cashierId} AND status = 'open'
            """,
            r => (Id: r.Id(0), Revision: r.GetInt32(1), Customer: r.MaybeId(2))
        );
        return found.Id == Guid.Empty
            ? null
            : new StoredBasket(found.Id, found.Revision, found.Customer, Lines(db, found.Id), Payments(db, found.Id));
    }

    public static Guid Start(SqliteConnection db, RegisterFile register, Guid cashierId, DateTimeOffset at)
    {
        var id = Guid.CreateVersion7();
        db.Execute(
            $"""
            INSERT INTO sale_draft (id, org_id, device_id, branch_id, cashier_id, revision, totals, created_at, updated_at)
            VALUES ({id}, {register.OrgId}, {register.DeviceId}, {register.BranchId}, {cashierId}, 0, {"{}"}, {at}, {at})
            """
        );
        return id;
    }

    /// <summary>Every change moves the basket on by one, so a charge can name exactly the basket the cashier saw.</summary>
    public static void Touch(SqliteConnection db, Guid basketId, DateTimeOffset at) =>
        db.Execute($"UPDATE sale_draft SET revision = revision + 1, updated_at = {at} WHERE id = {basketId}");

    /// <summary>A basket has a few dozen lines at most, so they are written again whole.</summary>
    public static void Save(SqliteConnection db, RegisterFile register, Guid basketId, IReadOnlyList<DraftLine> lines)
    {
        db.Execute($"DELETE FROM sale_draft_line WHERE draft_id = {basketId}");
        foreach (var (position, line) in lines.Index())
            db.Execute(
                $"""
                INSERT INTO sale_draft_line (id, org_id, draft_id, position, product_id, quantity_thousandths, label, discount,
                  override_price, override_reason, override_approver_id)
                VALUES ({line.Id}, {register.OrgId}, {basketId}, {position}, {line.ProductId}, {line.QuantityThousandths},
                  {(line.Label is null ? null : JsonSerializer.Serialize(line.Label, LocalJson.Default.DraftLabel))},
                  {line.Discount}, {line.Override?.Price}, {line.Override?.Reason}, {line.Override?.ApproverId})
                """
            );
    }

    public static void Insert(SqliteConnection db, RegisterFile register, Guid basketId, BasketPayment payment, DateTimeOffset at)
    {
        var tender = payment.Tender;
        db.Execute(
            $"""
            INSERT INTO sale_draft_tender (id, org_id, draft_id, position, kind, amount, reference, approval_code, last4, phone,
              network, points, status, created_at)
            VALUES ({tender.Id}, {register.OrgId}, {basketId},
              (SELECT coalesce(max(position), -1) + 1 FROM sale_draft_tender WHERE draft_id = {basketId}),
              {tender.Kind}, {tender.Amount}, {tender.Reference}, {tender.ApprovalCode}, {tender.Last4}, {payment.Phone},
              {tender.Network}, {tender.Points}, {payment.Status}, {at})
            """
        );
    }

    public static void Delete(SqliteConnection db, Guid basketId)
    {
        db.Execute($"DELETE FROM sale_draft_tender WHERE draft_id = {basketId}");
        db.Execute($"DELETE FROM sale_draft_line WHERE draft_id = {basketId}");
        db.Execute($"DELETE FROM sale_draft WHERE id = {basketId}");
    }

    private static List<DraftLine> Lines(SqliteConnection db, Guid basketId) =>
        db.Query(
            $"""
            SELECT id, product_id, quantity_thousandths, discount, label, override_price, override_reason, override_approver_id
            FROM sale_draft_line WHERE draft_id = {basketId} ORDER BY position
            """,
            r => new DraftLine(
                r.Id(0),
                r.Id(1),
                r.GetInt64(2),
                r.GetInt64(3),
                r.Text(4) is { } label ? JsonSerializer.Deserialize(label, LocalJson.Default.DraftLabel) : null,
                r.Long(5) is { } price ? new DraftOverride(price, r.Text(6) ?? "", r.MaybeId(7)) : null
            )
        );

    private static List<BasketPayment> Payments(SqliteConnection db, Guid basketId) =>
        db.Query(
            $"""
            SELECT t.id, t.kind, t.amount, t.reference, t.approval_code, t.last4, t.network, t.points, t.status, t.phone,
              p.failure_reason, t.created_at
            FROM sale_draft_tender t LEFT JOIN payment_intent p ON p.org_id = t.org_id AND p.reference = t.reference
            WHERE t.draft_id = {basketId} ORDER BY t.position
            """,
            r => new BasketPayment(
                new SaleTender(r.Id(0), r.GetString(1), r.GetInt64(2), r.Text(3), r.Text(4), r.Text(5), r.Text(6), r.Long(7)),
                r.GetString(8),
                r.Text(9),
                r.Text(10),
                r.Time(11)
            )
        );
}
