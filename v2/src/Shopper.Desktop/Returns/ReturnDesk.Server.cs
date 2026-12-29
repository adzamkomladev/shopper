using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Sync;

namespace Shopper.Desktop.Returns;

/// <summary>
/// Only the server knows what other registers took back of a sale, so it decides before money moves. What it is asked is
/// written down first: if its answer is lost, exactly that is asked again, and nothing is paid twice.
/// </summary>
public sealed partial class ReturnDesk
{
    /// <summary>Longer than connecting may take, so a server that is off is never mistaken for one that is slow.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Asks again about a return whose answer never came.</summary>
    public async Task<ReceiptDocument> ResumeAsync(Cashier cashier, FoundSale found, CancellationToken ct = default)
    {
        cashier.Require(Permissions.RequestRefund, clock.Read().Server);
        await store.ReadAsync(shifts.RequireOpen);
        var attempt = await store.ReadAsync(db => Attempt(db, found.Sold.Sale.Id))
            ?? throw new RuleException("SALE_CHANGED", "That return is finished already. Open the sale again.");
        // The original may have paid a wallet even if this box no longer has the record.
        var uncertain = attempt.Restored || attempt.Event.Refund.Tender.Kind == TenderKinds.Momo;
        return await AskAsync(cashier, found, attempt.Event, allowOffline: false, ct, uncertain);
    }

    private async Task<ReceiptDocument> AskAsync(
        Cashier cashier,
        FoundSale found,
        RefundEvent refund,
        bool allowOffline,
        CancellationToken ct,
        bool restored = false
    )
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Patience);
        try
        {
            var proof = await store.ReadAsync(db =>
                db.First($"SELECT proof FROM host_session WHERE id = {refund.Refund.SessionId}", r => r.GetString(0))
            );
            using var body = JsonSerializer.SerializeToDocument(refund, DomainJson.Default.RefundEvent);
            var reply = await client.SendRefundAsync(
                new(refund.Refund.Id, proof ?? "", body.RootElement, restored),
                patience.Token
            );
            if (reply.Rejected is { } no)
                throw await RefusedAsync(refund, no.Code, no.Message, restored);
        }
        catch (ServerRefused refused)
        {
            throw await RefusedAsync(refund, refused.Code ?? "REFUSED", refused.Message, restored);
        }
        catch (Exception silent) when (silent is ServerUnreachable or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            // A sale made here can be returned offline, as it was sold. Once the server was asked, only it knows.
            if (allowOffline && silent is ServerUnreachable { Sent: false })
                return await RecordAsync(cashier, found, _ => refund, null);
            throw new RuleException(
                "REFUND_UNANSWERED",
                "The shop's server did not answer. Do not pay anything back yet: try again, and it will be returned once."
            );
        }
        return await RecordAsync(cashier, found, _ => refund, clock.Read().Server);
    }

    private async Task<RuleException> RefusedAsync(RefundEvent refund, string code, string message, bool restored)
    {
        if (restored && code is "NOT_FOUND" or "INVALID_REFERENCE")
            return new RuleException(
                "REFUND_UNANSWERED",
                "The restored server is still missing this sale. Let the original till sync, then try this return again."
            );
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

    private (RefundEvent Event, bool Restored)? Attempt(SqliteConnection db, Guid saleId) =>
        db.First<(RefundEvent, bool)?>(
            $"SELECT payload, restored FROM refund_attempt WHERE org_id = {register.OrgId} AND original_sale_id = {saleId}",
            r =>
            {
                using var stored = JsonDocument.Parse(r.GetString(0));
                return (RefundEvents.Decode(stored.RootElement), r.GetBoolean(1));
            }
        );

    private static void Forget(SqliteConnection db, Guid refundId) =>
        db.Execute($"DELETE FROM refund_attempt WHERE id = {refundId}");
}
