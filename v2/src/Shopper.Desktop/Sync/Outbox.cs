using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Sync;

/// <summary>
/// The sales waiting for the server, oldest first. A sale leaves only when the server names it as accepted, so a lost
/// answer means sending it again, and the server recognises it by its local id.
/// </summary>
internal sealed class Outbox(RegisterFile register, LocalStore store, LocalCommands commands)
{
    private const int LargestBatch = 200;
    private const int LargestBytes = 900_000;

    public Task<(int Pending, int Blocked)> CountAsync() =>
        store.ReadAsync(db =>
            db.First(
                $"""
                SELECT count(*) FILTER (WHERE blocked_reason IS NULL), count(*) FILTER (WHERE blocked_reason IS NOT NULL)
                FROM outbox WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                """,
                r => (r.GetInt32(0), r.GetInt32(1))
            )
        );

    /// <summary>The next sales and the proofs of the sessions that made them, or null when nothing waits.</summary>
    public Task<PushRequest?> NextAsync(int most = LargestBatch) =>
        store.ReadAsync(db =>
        {
            var rows = db.Query(
                $"""
                SELECT o.event, json_extract(l.payload, '$.sessionId'), coalesce(s.proof, '') FROM outbox o
                JOIN local_sale l ON l.org_id = o.org_id AND l.device_id = o.device_id AND l.local_id = o.local_id
                LEFT JOIN host_session s ON s.id = json_extract(l.payload, '$.sessionId')
                WHERE o.org_id = {register.OrgId} AND o.device_id = {register.DeviceId} AND o.blocked_reason IS NULL
                ORDER BY o.local_seq LIMIT {Math.Min(most, LargestBatch)}
                """,
                r => (Event: r.GetString(0), Proof: new SessionProof(r.Id(1), r.GetString(2)))
            );
            if (rows.Count == 0)
                return null;
            var bytes = 0;
            var fits = rows.TakeWhile((row, i) => (bytes += row.Event.Length) <= LargestBytes || i == 0).ToList();
            return new PushRequest(
                Guid.CreateVersion7(),
                Protocol.Version,
                [.. fits.Select(r => JsonDocument.Parse(r.Event).RootElement)],
                [.. fits.Select(r => r.Proof).DistinctBy(p => p.SessionId).Select(p => HostSessions.Complete(db, p))],
                ReceiptNumbers.LastUsed(db, register)
            );
        });

    public Task SettleAsync(PushResponse answer) => commands.RunAsync("till.sync.update", new LocalActor(), db =>
        {
            foreach (var sale in answer.Accepted)
            {
                db.Execute(
                    $"""
                    UPDATE local_sale SET store_sequence = {sale.Sequence}, occurred_at = {sale.OccurredAt}
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND local_id = {sale.LocalId}
                    """
                );
                db.Execute(
                    $"""
                    DELETE FROM outbox
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND local_id = {sale.LocalId}
                    """
                );
            }
            foreach (var sale in answer.Rejected)
                db.Execute(
                    $"""
                    UPDATE outbox SET blocked_reason = {$"{sale.Code}: {sale.Message}"}, attempts = attempts + 1
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND local_id = {sale.LocalId}
                    """
                );
            ReceiptNumbers.Keep(db, register, answer.Receipts);
            var payload = new JsonObject
            {
                ["accepted"] = new JsonArray([.. answer.Accepted.Select(s => JsonValue.Create(s.LocalId.ToString()))]),
                ["rejected"] = new JsonArray([
                    .. answer.Rejected.Select(s => new JsonObject { ["id"] = s.LocalId.ToString(), ["code"] = s.Code }),
                ]),
            };
            return (0, new LocalAudit(payload));
        });

    /// <summary>Compare each queue separately. An older box may only report sales.</summary>
    public async Task ReplayAsync(HandshakeResponse box)
    {
        var acknowledged = await store.ReadAsync(db =>
        {
            long Count(LocalName table) =>
                db.First(
                    $"""
                    SELECT count(*) FROM {table} WHERE org_id = {register.OrgId}
                      AND device_id = {register.DeviceId} AND accepted_at IS NOT NULL
                    """,
                    r => r.GetInt64(0)
                );
            var sales = db.First(
                $"""
                SELECT count(*) FROM local_sale WHERE org_id = {register.OrgId}
                  AND device_id = {register.DeviceId} AND store_sequence IS NOT NULL
                """,
                r => r.GetInt64(0)
            );
            return (
                Sales: sales,
                Stock: Count(new("stock_document")),
                Refunds: Count(new("refund")),
                Payments: Count(new("account_payment")),
                Customers: Count(new("customer_upload")),
                Shifts: Count(new("shift"))
            );
        });
        var lostSales = acknowledged.Sales > box.Held;
        var lostStock = box.HeldStock is { } count ? acknowledged.Stock > count : lostSales;
        if (
            !lostSales
            && !lostStock
            && !(acknowledged.Refunds > box.HeldRefunds)
            && !(acknowledged.Payments > box.HeldPayments)
            && !(acknowledged.Customers > box.HeldCustomers)
            && !(acknowledged.Shifts > box.HeldShifts)
        )
            return;
        await commands.RunAsync("till.sync.replay", new LocalActor(), db =>
        {
            void Resend(LocalName table) =>
                db.Execute(
                    $"""
                    UPDATE {table} SET accepted_at = NULL, attempts = 0, next_attempt_at = NULL, result = coalesce(result, {"{}"})
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND accepted_at IS NOT NULL
                    """
                );
            if (lostStock)
                Resend(new("stock_document"));
            db.Execute(
                $"UPDATE refund_attempt SET restored = 1 WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}"
            );
            Resend(new("customer_upload"));
            Resend(new("account_payment"));
            Resend(new("refund"));
            Resend(new("shift"));
            // A crash after sending can leave even the attempt count at zero. Never risk a second wallet payout.
            db.Execute(
                $"""
                UPDATE refund SET result = {"{}"}, next_attempt_at = NULL
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                  AND accepted_at IS NULL AND result IS NULL AND blocked_code IS NULL
                  AND json_extract(payload, '$.refund.tender.kind') = {TenderKinds.Momo}
                """
            );
            var audit = new JsonObject
            {
                ["held"] = box.Held,
                ["heldStock"] = box.HeldStock,
                ["heldRefunds"] = box.HeldRefunds,
                ["heldPayments"] = box.HeldPayments,
                ["heldCustomers"] = box.HeldCustomers,
                ["heldShifts"] = box.HeldShifts,
            };
            if (!lostSales)
                return (0, new LocalAudit(audit));
            db.Execute($"UPDATE receipt_output SET uploaded_at=NULL,next_upload_at=NULL WHERE org_id={register.OrgId}");
            var sales = db.Query(
                $"""
                SELECT local_id, payload FROM local_sale WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                  AND store_sequence IS NOT NULL ORDER BY local_id
                """,
                r => (Id: r.Id(0), Payload: r.GetString(1))
            );
            foreach (var (id, payload) in sales)
            {
                // Kept without its version: read as whichever it was, and sent as today's.
                var sale = new SaleEvent(SaleEvent.Version, SaleEvent.Recorded, SaleEvents.Stored(payload));
                SaleRows.Queue(db, register, id, JsonSerializer.Serialize(sale, DomainJson.Default.SaleEvent));
                db.Execute(
                    $"""
                    UPDATE local_sale SET store_sequence = NULL
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND local_id = {id}
                    """
                );
            }
            audit["replayed"] = sales.Count;
            return (0, new LocalAudit(audit));
        });
    }
}
