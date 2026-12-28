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
                [.. fits.Select(r => r.Proof).DistinctBy(p => p.SessionId)],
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

    /// <summary>
    /// A server restored from an older backup holds fewer of this till's sales than it acknowledged. It cannot say which,
    /// so all of them go up again unchanged and it keeps one of each. So do the refunds, customers and payments it took.
    /// </summary>
    public async Task ReplayAsync(long held)
    {
        var acknowledged = await store.ReadAsync(db =>
            db.First(
                $"""
                SELECT count(*) FROM local_sale
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND store_sequence IS NOT NULL
                """,
                r => r.GetInt64(0)
            )
        );
        if (acknowledged <= held)
            return;
        await commands.RunAsync("till.sync.replay", new LocalActor(), db =>
        {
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
            db.Execute(
                $"UPDATE refund_attempt SET restored = 1 WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}"
            );
            // shortcut: found by the count of sales alone; have the box count these too when a shop restores between two sales.
            foreach (var table in (LocalName[])[new("customer_upload"), new("account_payment"), new("refund")])
                db.Execute(
                    $"""
                    UPDATE {table} SET accepted_at = NULL, attempts = 0, next_attempt_at = NULL, result = coalesce(result, {"{}"})
                    WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND accepted_at IS NOT NULL
                    """
                );
            return (0, new LocalAudit(new JsonObject { ["held"] = held, ["replayed"] = sales.Count }));
        });
    }
}
