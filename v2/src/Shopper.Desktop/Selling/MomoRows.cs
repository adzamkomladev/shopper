using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>A MoMo payment this till asked for, that is on no sale yet.</summary>
public sealed record FreePayment(string Reference, long Amount, string Phone, string Network, string Status, DateTimeOffset At);

/// <summary>A payment whose answer has not come, and the proof of the cashier who may ask about it.</summary>
internal sealed record OpenPayment(string Reference, string Proof, DateTimeOffset At);

/// <summary>
/// The till's own record of every MoMo payment it asked for, written before the server hears of it, so money that moved
/// is never forgotten here.
/// </summary>
internal static class MomoRows
{
    public static void Start(
        SqliteConnection db,
        RegisterFile register,
        Guid cashierId,
        MomoRequest request,
        (string Shown, string Fingerprint) phone,
        DateTimeOffset at
    ) =>
        db.Execute(
            $"""
            INSERT INTO payment_intent (id, org_id, device_id, branch_id, cashier_id, reference, amount, phone, phone_fingerprint,
              network, status, created_at, updated_at)
            VALUES ({request.Reference}, {register.OrgId}, {register.DeviceId}, {register.BranchId}, {cashierId},
              {request.Reference}, {request.Amount}, {phone.Shown}, {phone.Fingerprint}, {request.Network},
              {MomoStatus.Pending}, {at}, {at})
            """
        );

    /// <summary>
    /// Keeps what the server says. Money that came in is never taken back, and a payment that ended reopens only if the
    /// money came in after all.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    public static bool Update(SqliteConnection db, Guid orgId, MomoView view, DateTimeOffset at)
    {
        var moved = db.Execute(
            $"""
            UPDATE payment_intent SET status = {view.Status}, failure_reason = {view.FailureReason}, updated_at = {at}
            WHERE org_id = {orgId} AND reference = {view.Reference} AND amount = {view.Amount} AND network = {view.Network}
              AND status <> {view.Status} AND (status IN ('pending', 'otp') OR {view.Status} = 'confirmed')
            """
        );
        if (moved == 0)
            return false;
        db.Execute(
            $"UPDATE sale_draft_tender SET status = {view.Status} WHERE org_id = {orgId} AND reference = {view.Reference}"
        );
        // The basket on the screen is no longer the one that will be charged.
        db.Execute(
            $"""
            UPDATE sale_draft SET revision = revision + 1, updated_at = {at}
            WHERE id IN (SELECT draft_id FROM sale_draft_tender WHERE org_id = {orgId} AND reference = {view.Reference})
            """
        );
        return true;
    }

    /// <summary>Ties a finished sale's payments to it, so none of them can pay for a second one.</summary>
    public static void Use(SqliteConnection db, Guid orgId, SaleSnapshot sale)
    {
        foreach (var reference in sale.Tenders.Where(t => t.Kind == TenderKinds.Momo).Select(t => t.Reference))
            db.Execute($"UPDATE payment_intent SET sale_id = {sale.Id} WHERE org_id = {orgId} AND reference = {reference}");
    }

    public static MomoView? One(SqliteConnection db, Guid orgId, string reference) =>
        db.First(
            $"""
            SELECT reference, amount, phone, network, status, failure_reason FROM payment_intent
            WHERE org_id = {orgId} AND reference = {reference}
            """,
            r => new MomoView(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Text(5))
        );

    public static string? Fingerprint(SqliteConnection db, Guid orgId, string reference) =>
        db.First($"SELECT phone_fingerprint FROM payment_intent WHERE org_id = {orgId} AND reference = {reference}", r =>
            r.Text(0)
        );

    /// <summary>What this cashier's customers paid that is on no basket, such as an approval that came after its time.</summary>
    public static List<FreePayment> Free(SqliteConnection db, RegisterFile register, Guid cashierId) =>
        db.Query(
            $"""
            SELECT reference, amount, phone, network, status, created_at FROM payment_intent p
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND cashier_id = {cashierId}
              AND sale_id IS NULL AND status IN ('pending', 'otp', 'confirmed')
              AND NOT EXISTS (SELECT 1 FROM sale_draft_tender t JOIN sale_draft d ON d.id = t.draft_id
                WHERE t.org_id = p.org_id AND t.reference = p.reference AND d.status <> 'voided')
            ORDER BY created_at
            """,
            r => new FreePayment(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5))
        );

    /// <summary>
    /// The proofs of cashiers with a payment that ended here without the money. The network can still take it afterwards,
    /// and only the server hears of that. Someone signed in is asked for however long ago it was: this till may have been
    /// off or offline since.
    /// </summary>
    public static List<string> Ended(SqliteConnection db, RegisterFile register, DateTimeOffset since) =>
        db.Query(
            $"""
            SELECT DISTINCT (SELECT s.proof FROM host_session s WHERE s.org_id = p.org_id AND s.user_id = p.cashier_id
              ORDER BY s.issued_at DESC LIMIT 1) FROM payment_intent p
            WHERE p.org_id = {register.OrgId} AND p.device_id = {register.DeviceId} AND p.status IN ('failed', 'expired')
              AND p.sale_id IS NULL AND (p.created_at > {since} OR EXISTS (SELECT 1 FROM host_session s
                WHERE s.org_id = p.org_id AND s.user_id = p.cashier_id AND s.expires_at > {DateTimeOffset.UtcNow}))
            """,
            r => r.Text(0) ?? ""
        );

    public static List<OpenPayment> Unanswered(SqliteConnection db, RegisterFile register) =>
        db.Query(
            $"""
            SELECT p.reference, (SELECT s.proof FROM host_session s WHERE s.org_id = p.org_id AND s.user_id = p.cashier_id
              ORDER BY s.issued_at DESC LIMIT 1), p.created_at FROM payment_intent p
            WHERE p.org_id = {register.OrgId} AND p.device_id = {register.DeviceId} AND p.status IN ('pending', 'otp')
              AND p.sale_id IS NULL ORDER BY p.created_at
            """,
            r => new OpenPayment(r.GetString(0), r.Text(1) ?? "", r.Time(2))
        );
}
