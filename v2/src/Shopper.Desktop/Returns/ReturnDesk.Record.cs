using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Sync;

namespace Shopper.Desktop.Returns;

public sealed partial class ReturnDesk
{
    /// <summary>
    /// A refund the server may already have taken, though its answer was lost. Trying again sends exactly this one, so it
    /// cannot be paid twice.
    /// </summary>
    private RefundEvent? _unanswered;

    /// <returns>The refund's receipt, which for a VAT invoice is its credit note.</returns>
    public async Task<ReceiptDocument> RefundAsync(
        Cashier cashier,
        FoundSale found,
        ReturnOrder order,
        CancellationToken ct = default
    )
    {
        cashier.Require(Permissions.RequestRefund, clock.Read().Server);
        await store.ReadAsync(shifts.RequireOpen);
        if (order.ManagerId is null && found.NeedsManager)
            throw new RuleException("APPROVAL_REQUIRED", "A manager has to approve this return with their PIN.");
        // Priced first: a manager should not type their PIN for a return that cannot be made.
        var rounding = await store.ReadAsync(db => catalogue.References(db).Settings.CashRounding);
        _ = Build(cashier, found.Sold, order, null, null, rounding);
        Guid? approver = order.ManagerId is { } manager
            ? await approvals.ApproveAsync(cashier, manager, order.Pin ?? "", Permissions.ApproveRefund)
            : null;
        if (found.Here)
            return await RecordAsync(cashier, found, db =>
            {
                if (PastSales.RefundsOf(db, register, found.Sold.Sale.Id).Count != found.Seen)
                    throw new RuleException("SALE_CHANGED", "Something of this sale came back since. Open it again.");
                var number = ReceiptNumbers.Take(db, register).Number;
                return Build(cashier, found.Sold, order, approver, number, rounding);
            });
        var refund =
            _unanswered?.Refund.Id == order.Id
                ? _unanswered
                : Build(cashier, found.Sold, order, approver, await ReserveAsync(cashier), rounding);
        await AskAsync(cashier, refund, ct);
        var receipt = await RecordAsync(cashier, found, _ => refund);
        _unanswered = null;
        return receipt;
    }

    /// <summary>Only the server knows what other registers took back of a sale made elsewhere, so it decides before money moves.</summary>
    private async Task AskAsync(Cashier cashier, RefundEvent refund, CancellationToken ct)
    {
        try
        {
            using var body = JsonSerializer.SerializeToDocument(refund, DomainJson.Default.RefundEvent);
            var reply = await client.SendRefundAsync(new(refund.Refund.Id, cashier.Session.Token, body.RootElement), ct);
            if (reply.Rejected is not { } no)
                return;
            _unanswered = null;
            throw new RuleException(no.Code, no.Message);
        }
        catch (ServerRefused refused)
        {
            throw new RuleException(refused.Code ?? "REFUSED", refused.Message);
        }
        catch (ServerUnreachable)
        {
            _unanswered = refund;
            throw new RuleException(
                "OFFLINE",
                "The shop's server did not answer. Do not pay anything back yet: try again, and it will be returned once."
            );
        }
    }

    private Task<string> ReserveAsync(Cashier cashier) =>
        commands.RunAsync("refund.credit_note.reserve", cashier.Actor(clock.Read().Device), db =>
        {
            var number = ReceiptNumbers.Take(db, register).Number;
            return (number, new LocalAudit(new JsonObject { ["creditNoteNumber"] = number }));
        });

    private Task<ReceiptDocument> RecordAsync(Cashier cashier, FoundSale found, Func<SqliteConnection, RefundEvent> build) =>
        commands.RunAsync("refund.record", cashier.Actor(clock.Read().Device), db =>
        {
            var shift = shifts.RequireOpen(db);
            var made = build(db);
            var refund = made.Refund;
            var original = found.Sold.Sale;
            var names = SaleRows.Names(db, register, cashier, catalogue.References(db).Settings.Tin);
            var receipt = ReceiptBuilder.Build(refund, original.ReceiptNumber, original.Customer, names);
            DateTimeOffset? accepted = found.Here ? null : refund.At;
            Guid? saleId = found.Here ? original.Id : null;
            var sold = found.Here ? null : JsonSerializer.Serialize(found.Sold, ContractsJson.Default.SoldSale);
            db.Execute(
                $"""
                INSERT INTO refund (id, org_id, device_id, original_sale_id, origin, original, payload, receipt, session_id,
                  shift_id, created_at, accepted_at)
                VALUES ({refund.Id}, {register.OrgId}, {register.DeviceId}, {original.Id}, {(found.Here ? "local" : "server")},
                  {sold}, {JsonSerializer.Serialize(made, DomainJson.Default.RefundEvent)},
                  {JsonSerializer.Serialize(receipt, DomainJson.Default.ReceiptDocument)}, {refund.SessionId}, {shift.Id},
                  {refund.At}, {accepted})
                """
            );
            foreach (var line in refund.Lines)
                db.Execute(
                    $"""
                    INSERT INTO stock_movement (id, org_id, device_id, branch_id, product_id, sale_id, sale_line_id, refund_id,
                      refund_line_id, quantity_thousandths, reason, occurred_at)
                    VALUES ({Guid.CreateVersion7()}, {register.OrgId}, {register.DeviceId}, {register.BranchId},
                      {line.ProductId}, {saleId}, {(saleId is null ? (Guid?)null : line.OriginalLineId)},
                      {refund.Id}, {line.Id}, {line.Tax.QuantityThousandths}, 'return', {refund.At})
                    """
                );
            var audit = new JsonObject
            {
                ["refundId"] = refund.Id.ToString(),
                ["originalSaleId"] = original.Id.ToString(),
                ["origin"] = found.Here ? "local" : "server",
                ["tender"] = refund.Tender.Kind,
                ["total"] = refund.Total,
                ["lines"] = new JsonArray([
                    .. refund.Lines.Select(l => new JsonObject
                    {
                        ["originalLineId"] = l.OriginalLineId.ToString(),
                        ["quantityThousandths"] = l.Tax.QuantityThousandths,
                    }),
                ]),
            };
            return (receipt, new LocalAudit(audit, "refund", refund.Id, refund.ApproverId, refund.Reason));
        });
}
