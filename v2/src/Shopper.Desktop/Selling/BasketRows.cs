using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>A basket as it is stored. Prices are not: they are worked out again each time it is shown.</summary>
internal sealed record StoredBasket(Guid Id, int Revision, IReadOnlyList<DraftLine> Lines, IReadOnlyList<SaleTender> Tenders);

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
        if (found.Id == Guid.Empty)
            return null;
        if (found.Customer is not null)
            throw new RuleException(
                "NOT_SUPPORTED_YET",
                "This basket has a customer on it, which this version cannot charge yet. Empty it and scan the goods again."
            );
        return new StoredBasket(found.Id, found.Revision, Lines(db, found.Id), Tenders(db, found.Id));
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

    public static void Insert(SqliteConnection db, RegisterFile register, Guid basketId, SaleTender tender, DateTimeOffset at) =>
        db.Execute(
            $"""
            INSERT INTO sale_draft_tender (id, org_id, draft_id, position, kind, amount, approval_code, last4, status, created_at)
            VALUES ({tender.Id}, {register.OrgId}, {basketId},
              (SELECT coalesce(max(position), -1) + 1 FROM sale_draft_tender WHERE draft_id = {basketId}),
              {tender.Kind}, {tender.Amount}, {tender.ApprovalCode}, {tender.Last4}, 'applied', {at})
            """
        );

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

    /// <summary>Only payments that were taken. MoMo still waiting for its answer blocks the sale instead.</summary>
    private static List<SaleTender> Tenders(SqliteConnection db, Guid basketId)
    {
        var rows = db.Query(
            $"""
            SELECT id, kind, amount, reference, approval_code, last4, network, points, status FROM sale_draft_tender
            WHERE draft_id = {basketId} ORDER BY position
            """,
            r =>
                (
                    Tender: new SaleTender(
                        r.Id(0),
                        r.GetString(1),
                        r.GetInt64(2),
                        r.Text(3),
                        r.Text(4),
                        r.Text(5),
                        r.Text(6),
                        r.Long(7)
                    ),
                    Status: r.GetString(8)
                )
        );
        if (rows.Any(r => r.Status is "pending" or "otp"))
            throw new RuleException(
                "PAYMENT_UNCONFIRMED",
                "A MoMo payment on this basket never got its answer. Call support before you use this till."
            );
        return [.. rows.Where(r => r.Status is "applied" or "confirmed").Select(r => r.Tender)];
    }
}
