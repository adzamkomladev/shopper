using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Sync;

namespace Shopper.Desktop.Returns;

/// <summary>
/// Only the server knows what other registers took back of a sale, so it decides before money moves. What it is asked is
/// written down first: if its answer is lost, exactly that is asked again, and nothing is paid twice.
/// </summary>
public sealed partial class ReturnDesk
{
    /// <summary>A sale made here can wait for the server until later, as every other sale does. A customer cannot.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Asks again about a return whose answer never came.</summary>
    public async Task<ReceiptDocument> ResumeAsync(Cashier cashier, FoundSale found, CancellationToken ct = default)
    {
        cashier.Require(Permissions.RequestRefund, clock.Read().Server);
        await store.ReadAsync(shifts.RequireOpen);
        var refund = await store.ReadAsync(db => Attempt(db, found.Sold.Sale.Id))
            ?? throw new RuleException("SALE_CHANGED", "That return is finished already. Open the sale again.");
        return await AskAsync(cashier, found, refund, ct);
    }

    private async Task<ReceiptDocument> AskAsync(Cashier cashier, FoundSale found, RefundEvent refund, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (found.Here)
            patience.CancelAfter(Patience);
        try
        {
            var proof = await store.ReadAsync(db =>
                db.First($"SELECT proof FROM host_session WHERE id = {refund.Refund.SessionId}", r => r.GetString(0))
            );
            using var body = JsonSerializer.SerializeToDocument(refund, DomainJson.Default.RefundEvent);
            var reply = await client.SendRefundAsync(new(refund.Refund.Id, proof ?? "", body.RootElement), patience.Token);
            if (reply.Rejected is { } no)
                throw await RefusedAsync(refund, no.Code, no.Message);
        }
        catch (ServerRefused refused)
        {
            throw await RefusedAsync(refund, refused.Code ?? "REFUSED", refused.Message);
        }
        catch (Exception silent) when (silent is ServerUnreachable or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            if (found.Here)
                return await RecordAsync(cashier, found, _ => refund, null);
            throw new RuleException(
                "REFUND_UNANSWERED",
                "The shop's server did not answer. Do not pay anything back yet: try again, and it will be returned once."
            );
        }
        return await RecordAsync(cashier, found, _ => refund, clock.Read().Server);
    }

    private async Task<RuleException> RefusedAsync(RefundEvent refund, string code, string message)
    {
        await commands.RunAsync("refund.refused", new LocalActor(), db =>
        {
            Forget(db, refund.Refund.Id);
            return (0, new LocalAudit(new JsonObject { ["code"] = code }, "refund", refund.Refund.Id));
        });
        return new RuleException(code, message);
    }

    private Task<RefundEvent> ReserveAsync(Cashier cashier, Func<SqliteConnection, RefundEvent> make) =>
        commands.RunAsync("refund.credit_note.reserve", cashier.Actor(clock.Read().Device), db =>
        {
            var made = make(db);
            var refund = made.Refund;
            db.Execute(
                $"""
                INSERT INTO refund_attempt (id, org_id, device_id, original_sale_id, payload, created_at)
                VALUES ({refund.Id}, {register.OrgId}, {register.DeviceId}, {refund.OriginalSaleId},
                  {JsonSerializer.Serialize(made, DomainJson.Default.RefundEvent)}, {refund.At})
                """
            );
            var audit = new JsonObject { ["creditNoteNumber"] = refund.CreditNoteNumber };
            return (made, new LocalAudit(audit, "refund", refund.Id));
        });

    private RefundEvent? Attempt(SqliteConnection db, Guid saleId) =>
        db.First($"SELECT payload FROM refund_attempt WHERE org_id = {register.OrgId} AND original_sale_id = {saleId}", r =>
        {
            using var stored = JsonDocument.Parse(r.GetString(0));
            return RefundEvents.Decode(stored.RootElement);
        });

    private static void Forget(SqliteConnection db, Guid refundId) =>
        db.Execute($"DELETE FROM refund_attempt WHERE id = {refundId}");
}
